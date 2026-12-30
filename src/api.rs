//! Redmine REST API の同期クライアント。

use std::io::Read;
use std::sync::Arc;
use std::time::Duration;

use serde::Serialize;
use serde::de::DeserializeOwned;
use serde_json::{Value, json};
use ureq::Body;
use ureq::http::{Request, Response, header};
use ureq::tls::{RootCerts, TlsConfig};
use url::Url;

use crate::auth::ApiKey;
use crate::config::BaseUrl;
use crate::error::{Error, Result};
use crate::models::{
    Attachment, Issue, IssueUpdate, Named, NewIssue, Project, Status, User, Version,
};

const API_KEY_HEADER: &str = "X-Redmine-API-Key";
const CONNECT_TIMEOUT: Duration = Duration::from_secs(15);
const RESPONSE_TIMEOUT: Duration = Duration::from_secs(100);
const MAX_JSON_BYTES: u64 = 64 * 1024 * 1024;
const MAX_REDIRECTS: usize = 5;
/// Redmine が 1 回の応答で返す件数の上限。
const PAGE_SIZE: usize = 100;
/// 検索結果から取り込むチケット数の上限。ID を URL に並べるため、長さを抑える。
const MAX_SEARCH_HITS: usize = 500;

pub type Query = Vec<(&'static str, String)>;

pub struct Client {
    agent: ureq::Agent,
    base: BaseUrl,
    key: ApiKey,
    verbose: bool,
}

/// GET の転送にどこまで従うか。
#[derive(Clone, Copy)]
enum Redirects {
    SameOrigin,
    /// 添付ファイルの本体は、別のストレージから配られることがある。
    AnyOrigin,
}

/// 検索で見つかったチケットの ID。
pub struct SearchHits {
    pub ids: Vec<u32>,
    pub truncated: bool,
}

impl Client {
    // rustls は耐量子暗号に対応していないことを理由に ring を非推奨としている。
    // aws-lc-rs は起動ごとの乱数源の初期化に時間がかかり、短命な CLI には向かない。
    #[expect(deprecated, reason = "ring keeps startup fast; see the comment above")]
    pub fn new(base: BaseUrl, key: ApiKey, verbose: bool) -> Self {
        let tls = TlsConfig::builder()
            .root_certs(RootCerts::PlatformVerifier)
            .unversioned_rustls_crypto_provider(Arc::new(rustls::crypto::ring::default_provider()))
            .build();
        let agent = ureq::Agent::config_builder()
            .tls_config(tls)
            .http_status_as_error(false)
            // API キーを別のホストへ渡さないよう、リダイレクトは `next_hop` で判断する。
            .max_redirects(0)
            .max_redirects_will_error(false)
            .timeout_connect(Some(CONNECT_TIMEOUT))
            .timeout_recv_response(Some(RESPONSE_TIMEOUT))
            .user_agent(concat!("redmine-cli/", env!("CARGO_PKG_VERSION")))
            .build()
            .new_agent();
        Self {
            agent,
            base,
            key,
            verbose,
        }
    }

    pub fn base(&self) -> &BaseUrl {
        &self.base
    }

    pub fn current_user(&self) -> Result<User> {
        self.object("users/current.json", &[], "user")
    }

    /// ログイン時に API キーを確かめる。リダイレクト先が認証なしで成功を返しても、
    /// 入力された URL とキーの組を確かめたことにはならないため、リダイレクトは追わない。
    pub fn verify_login(&self) -> Result<User> {
        let url = self.base.join("users/current.json");
        let response = self.get_once(&url)?;
        self.refuse_redirect(&response, &url, "login check")?;
        extract(decode(check(response)?, &url)?, "user", &url)
    }

    pub fn issues(&self, filter: &Query, limit: usize, offset: usize) -> Result<Vec<Issue>> {
        self.collect("issues.json", filter, "issues", Some(limit), offset)
            .map(|(issues, _)| issues)
    }

    pub fn search_issues(
        &self,
        text: &str,
        project: Option<u32>,
        open_only: bool,
    ) -> Result<SearchHits> {
        let path = match project {
            Some(id) => format!("projects/{id}/search.json"),
            None => "search.json".to_owned(),
        };
        let mut query = vec![("q", text.to_owned()), ("issues", "1".to_owned())];
        if open_only {
            query.push(("open_issues", "1".to_owned()));
        }
        let (hits, total): (Vec<Named>, _) =
            self.collect(&path, &query, "results", Some(MAX_SEARCH_HITS), 0)?;
        Ok(SearchHits {
            truncated: total.is_some_and(|total| total > hits.len()),
            ids: hits.into_iter().map(|hit| hit.id).collect(),
        })
    }

    pub fn issue(&self, id: u32, journals: bool) -> Result<Issue> {
        let include = if journals {
            "journals,attachments"
        } else {
            "attachments"
        };
        self.object(
            &format!("issues/{id}.json"),
            &[("include", include.to_owned())],
            "issue",
        )
        .map_err(|error| error.or_not_found(format!("issue #{id}")))
    }

    pub fn create_issue(&self, issue: &NewIssue) -> Result<Issue> {
        let url = self.base.join("issues.json");
        let response = self.write("POST", &url, &json!({ "issue": issue }))?;
        extract(decode(response, &url)?, "issue", &url)
    }

    pub fn update_issue(&self, id: u32, update: &IssueUpdate) -> Result<()> {
        let url = self.base.join(&format!("issues/{id}.json"));
        self.write("PUT", &url, &json!({ "issue": update }))
            .map(drop)
            .map_err(|error| error.or_not_found(format!("issue #{id}")))
    }

    pub fn users(&self, limit: Option<usize>) -> Result<Vec<User>> {
        self.list("users.json", "users", limit)
    }

    pub fn projects(&self) -> Result<Vec<Project>> {
        self.list("projects.json", "projects", None)
    }

    pub fn statuses(&self) -> Result<Vec<Status>> {
        self.object("issue_statuses.json", &[], "issue_statuses")
    }

    pub fn trackers(&self) -> Result<Vec<Named>> {
        self.object("trackers.json", &[], "trackers")
    }

    pub fn priorities(&self) -> Result<Vec<Named>> {
        self.object(
            "enumerations/issue_priorities.json",
            &[],
            "issue_priorities",
        )
    }

    pub fn versions(&self, project: u32) -> Result<Vec<Version>> {
        self.object(
            &format!("projects/{project}/versions.json"),
            &[],
            "versions",
        )
        .map_err(|error| error.or_not_found(format!("project {project}")))
    }

    pub fn attachment(&self, id: u32) -> Result<Attachment> {
        self.object(&format!("attachments/{id}.json"), &[], "attachment")
            .map_err(|error| error.or_not_found(format!("attachment #{id}")))
    }

    /// 添付ファイルの本体を開く。応答の `content_url` は別のホストを指すことがあるため使わない。
    pub fn download(&self, id: u32) -> Result<impl Read + use<>> {
        let url = self.base.join(&format!("attachments/download/{id}"));
        let response = self
            .get(url, Redirects::AnyOrigin)
            .map_err(|error| error.or_not_found(format!("attachment #{id}")))?;
        Ok(response.into_body().into_reader())
    }

    fn list<T: DeserializeOwned>(
        &self,
        path: &str,
        key: &str,
        limit: Option<usize>,
    ) -> Result<Vec<T>> {
        self.collect(path, &[], key, limit, 0)
            .map(|(items, _)| items)
    }

    /// `limit` 件に達するか最後のページに着くまで読み、サーバーが示す総件数とともに返す。
    fn collect<T: DeserializeOwned>(
        &self,
        path: &str,
        query: &[(&str, String)],
        key: &str,
        limit: Option<usize>,
        offset: usize,
    ) -> Result<(Vec<T>, Option<usize>)> {
        let mut items: Vec<T> = Vec::new();
        loop {
            let wanted = limit.map_or(PAGE_SIZE, |limit| PAGE_SIZE.min(limit - items.len()));
            let position = offset + items.len();
            let mut url = self.base.join(path);
            url.query_pairs_mut()
                .extend_pairs(query)
                .append_pair("limit", &wanted.to_string());
            if position > 0 {
                url.query_pairs_mut()
                    .append_pair("offset", &position.to_string());
            }
            let body: Value = decode(self.get(url.clone(), Redirects::SameOrigin)?, &url)?;
            let total = body["total_count"]
                .as_u64()
                .and_then(|total| usize::try_from(total).ok());
            let page: Vec<T> = extract(body, key, &url)?;
            let received = page.len();
            items.extend(page);

            let full = limit.is_some_and(|limit| items.len() >= limit);
            let last = received < wanted || total.is_none_or(|total| offset + items.len() >= total);
            if full || last {
                return Ok((items, total));
            }
        }
    }

    fn object<T: DeserializeOwned>(
        &self,
        path: &str,
        query: &[(&str, String)],
        key: &str,
    ) -> Result<T> {
        let mut url = self.base.join(path);
        if !query.is_empty() {
            url.query_pairs_mut().extend_pairs(query);
        }
        let response = self.get(url.clone(), Redirects::SameOrigin)?;
        extract(decode(response, &url)?, key, &url)
    }

    fn get(&self, mut url: Url, redirects: Redirects) -> Result<Response<Body>> {
        for _ in 0..=MAX_REDIRECTS {
            let response = self.get_once(&url)?;
            match self.next_hop(&response, &url, redirects)? {
                Some(next) => url = next,
                None => return check(response),
            }
        }
        let url = self.shown(&url);
        Err(Error::invalid(format!("too many redirects from {url}")))
    }

    /// 次に要求する転送先。転送でなければ `None`、従ってはならない転送ならエラーを返す。
    /// サーバーは転送先の URL にキーを埋め込めるため、ヘッダーを外すだけでなく URL も調べる。
    fn next_hop(
        &self,
        response: &Response<Body>,
        from: &Url,
        redirects: Redirects,
    ) -> Result<Option<Url>> {
        let Some(next) = redirect(response, from) else {
            return Ok(None);
        };
        let reason = if !next.username().is_empty() || next.password().is_some() {
            "the URL contains a user name or password"
        } else if from.scheme() == "https" && next.scheme() != "https" {
            "it would downgrade from HTTPS to HTTP"
        } else if self.trusts(&next) {
            return Ok(Some(next));
        } else if matches!(redirects, Redirects::SameOrigin) {
            "it is a different server; run 'redmine auth login' with the final URL"
        } else if self.key.appears_in(next.as_str()) {
            "the URL contains the API key"
        } else {
            return Ok(Some(next));
        };
        Err(Error::invalid(format!(
            "the server redirected the request to {}, which was not followed because {reason}",
            self.shown(&next)
        )))
    }

    fn get_once(&self, url: &Url) -> Result<Response<Body>> {
        let mut request = Request::get(url.as_str());
        if self.trusts(url) {
            request = request.header(API_KEY_HEADER, self.key.expose());
        }
        let request = request
            .body(())
            .expect("a parsed URL and a validated key form a valid request");
        self.log("GET", url);
        let response = self.agent.run(request).map_err(|e| network(url, e))?;
        self.log_status(&response);
        Ok(response)
    }

    fn write(&self, method: &str, url: &Url, body: &impl Serialize) -> Result<Response<Body>> {
        let body = serde_json::to_vec(body).expect("request models always serialize to JSON");
        let request = Request::builder()
            .method(method)
            .uri(url.as_str())
            .header(API_KEY_HEADER, self.key.expose())
            .header(header::CONTENT_TYPE, "application/json")
            .body(body)
            .expect("a parsed URL and a validated key form a valid request");
        self.log(method, url);
        let response = self.agent.run(request).map_err(|e| network(url, e))?;
        self.log_status(&response);
        // PUT や POST を追うと GET に変わり、更新されないまま成功に見える。
        self.refuse_redirect(&response, url, "update")?;
        check(response)
    }

    fn refuse_redirect(&self, response: &Response<Body>, from: &Url, what: &str) -> Result<()> {
        match redirect(response, from) {
            Some(next) => Err(Error::invalid(format!(
                "the server redirected the {what} to {}; run 'redmine auth login' with the final URL",
                self.shown(&next)
            ))),
            None => Ok(()),
        }
    }

    /// API キーを送ってよい宛先か。スキーム、ホスト、既定値を補ったポートがすべて基底 URL と一致する場合に限る。
    fn trusts(&self, url: &Url) -> bool {
        url.origin() == self.base.join("").origin()
    }

    fn log(&self, method: &str, url: &Url) {
        if self.verbose {
            eprintln!("> {method} {}", self.shown(url));
        }
    }

    /// 画面に出せる URL。エンコードされたキーは部分的に伏せられないため、URL 全体を伏せる。
    fn shown(&self, url: &Url) -> String {
        let text = self.key.redact(url.as_str());
        if self.key.appears_in(&text) {
            "[REDACTED]".to_owned()
        } else {
            text
        }
    }

    fn log_status(&self, response: &Response<Body>) {
        if self.verbose {
            eprintln!("< {}", response.status());
        }
    }
}

fn redirect(response: &Response<Body>, from: &Url) -> Option<Url> {
    if !matches!(response.status().as_u16(), 301 | 302 | 303 | 307 | 308) {
        return None;
    }
    let location = response.headers().get(header::LOCATION)?.to_str().ok()?;
    let next = from.join(location).ok()?;
    matches!(next.scheme(), "http" | "https").then_some(next)
}

fn network(url: &Url, source: ureq::Error) -> Error {
    Error::Network {
        url: url.origin().ascii_serialization(),
        source: Box::new(source),
    }
}

fn check(response: Response<Body>) -> Result<Response<Body>> {
    let status = response.status();
    if status.is_success() {
        return Ok(response);
    }
    // 本文は補足にすぎないため、読めなければ HTTP の状態だけを伝える。
    let details = response
        .into_body()
        .into_with_config()
        .limit(MAX_JSON_BYTES)
        .read_json::<Value>()
        .ok()
        .and_then(|body| {
            let errors: Vec<&str> = body["errors"]
                .as_array()?
                .iter()
                .filter_map(Value::as_str)
                .collect();
            (!errors.is_empty()).then(|| errors.join("; "))
        });
    let code = status.as_u16();
    let summary = match code {
        401 => "authentication failed (HTTP 401)".to_owned(),
        403 => "access denied (HTTP 403)".to_owned(),
        404 => "not found (HTTP 404)".to_owned(),
        422 => "the server rejected the request (HTTP 422)".to_owned(),
        _ => format!("the server returned HTTP {status}"),
    };
    Err(Error::Api {
        status: code,
        message: match details {
            Some(details) => format!("{summary}: {details}"),
            None => summary,
        },
    })
}

fn decode(response: Response<Body>, url: &Url) -> Result<Value> {
    let text = response
        .into_body()
        .into_with_config()
        .limit(MAX_JSON_BYTES)
        .read_to_string()
        .map_err(|error| network(url, error))?;
    serde_json::from_str(&text).map_err(|source| Error::Decode {
        url: url.to_string(),
        source,
    })
}

fn extract<T: DeserializeOwned>(mut body: Value, key: &str, url: &Url) -> Result<T> {
    let value = body.get_mut(key).map_or(Value::Null, Value::take);
    serde_json::from_value(value).map_err(|source| Error::Decode {
        url: url.to_string(),
        source,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_key_is_sent_only_to_the_same_scheme_host_and_port() {
        for (base, url, trusted) in [
            ("https://r.example", "https://r.example/x", true),
            ("https://r.example", "https://r.example:443/x", true),
            ("https://r.example:8443", "https://r.example:8443/x", true),
            ("https://r.example:8443", "https://r.example/x", false),
            ("https://r.example", "https://r.example:8443/x", false),
            ("http://r.example", "https://r.example/x", false),
            ("https://r.example", "http://r.example/x", false),
            ("https://r.example", "https://other.example/x", false),
        ] {
            let key = ApiKey::parse("secret").unwrap();
            let client = Client::new(BaseUrl::parse(base).unwrap(), key, false);
            let url = Url::parse(url).unwrap();
            assert_eq!(client.trusts(&url), trusted, "{base} -> {url}");
        }
    }

    #[test]
    fn redirects_are_followed_only_where_they_cannot_expose_the_key() {
        // (転送元, 転送先, JSON API が従うか, 添付ファイルの取得が従うか)
        for (from, to, api, download) in [
            ("https://r/a", "/b", true, true),
            ("https://r/a", "https://r/b?k=secret", true, true),
            ("https://r/a", "https://c/b", false, true),
            ("https://r/a", "http://c/b", false, false),
            ("https://r/a", "http://r/b", false, false),
            ("https://c/a", "http://c/b", false, false),
            ("https://r/a", "https://c/b?k=secret", false, false),
            ("https://r/a", "https://c/%73ecret", false, false),
            ("https://r/a", "https://c/%2573ecret", false, false),
            ("https://r/a", "https://SECRET.c/", false, false),
            ("https://r/a", "https://u:p@c/b", false, false),
            ("https://r/a", "https://u@r/b", false, false),
        ] {
            let base = BaseUrl::parse("https://r").unwrap();
            let client = Client::new(base, ApiKey::parse("secret").unwrap(), false);
            let response = Response::builder()
                .status(302)
                .header(header::LOCATION, to)
                .body(Body::builder().data(""))
                .unwrap();
            let from = Url::parse(from).unwrap();
            for (redirects, followed) in [
                (Redirects::SameOrigin, api),
                (Redirects::AnyOrigin, download),
            ] {
                let next = client.next_hop(&response, &from, redirects);
                assert_eq!(next.is_ok(), followed, "{from} -> {to}: {next:?}");
            }
        }
    }
}
