//! API キーの所在の解決と、保存、削除。

use std::fmt;

use percent_encoding::percent_decode_str;

use crate::api::Client;
use crate::config::{AuthStorage, BaseUrl, Config, Credential, Credentials, Profile};
use crate::context::Context;
use crate::error::{Error, Result};

/// `Debug` にも値を出さない API キー。
#[derive(Clone)]
pub struct ApiKey(String);

impl ApiKey {
    pub fn parse(input: &str) -> Result<Self> {
        let key = input.trim();
        if key.is_empty() {
            return Err(Error::invalid("the API key is empty"));
        }
        if !key.bytes().all(|byte| byte.is_ascii_graphic()) {
            return Err(Error::invalid(
                "the API key contains whitespace or invalid characters",
            ));
        }
        Ok(Self(key.to_owned()))
    }

    pub fn expose(&self) -> &str {
        &self.0
    }

    /// サーバーが送り返したキーを画面に出さないよう、`text` に含まれるキーを伏せる。
    pub fn redact(&self, text: &str) -> String {
        text.replace(&self.0, "[REDACTED]")
    }

    /// `text` にキーが含まれるか。ホスト名は小文字に直されるため大文字小文字を区別せず、
    /// パーセントエンコードは多重でも解いて調べる。
    pub fn appears_in(&self, text: &str) -> bool {
        let key = self.0.to_ascii_lowercase();
        let mut text = text.to_ascii_lowercase();
        loop {
            if text.contains(&key) {
                return true;
            }
            let decoded = percent_decode_str(&text)
                .decode_utf8_lossy()
                .to_ascii_lowercase();
            if decoded == text {
                return false;
            }
            text = decoded;
        }
    }
}

impl fmt::Debug for ApiKey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("ApiKey(***)")
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum KeySource {
    Env,
    Keyring,
    File,
}

impl fmt::Display for KeySource {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Env => "env",
            Self::Keyring => "keyring",
            Self::File => "file",
        })
    }
}

#[derive(Debug)]
pub struct Session {
    pub base: BaseUrl,
    pub key: ApiKey,
    pub source: KeySource,
}

/// 環境変数、プロファイルの `auth_storage` が指す保存先の順に API キーを探す。
/// 見つけたキーは、以後のエラー表示で伏せるよう `ctx` に登録する。
pub fn resolve(ctx: &mut Context, config: &Config) -> Result<Session> {
    let session = find(ctx, config)?;
    ctx.active_key = Some(session.key.clone());
    Ok(session)
}

fn find(ctx: &Context, config: &Config) -> Result<Session> {
    let base = server_url(ctx, config)?;
    if let Some(key) = ctx.var("REDMINE_API_KEY") {
        return Ok(Session {
            base,
            key: ApiKey::parse(&key)?,
            source: KeySource::Env,
        });
    }

    let name = config.current_profile();
    let storage = config
        .profiles
        .get(name)
        .map_or(AuthStorage::default(), |profile| profile.auth_storage);
    let account = account(&base, name);
    let (stored, source) = match storage {
        AuthStorage::Keyring => (ctx.secrets.get(&account)?, KeySource::Keyring),
        AuthStorage::File => (
            Credentials::load(ctx)?
                .profiles
                .remove(&account)
                .map(|credential| credential.api_key),
            KeySource::File,
        ),
    };
    let key = stored.ok_or_else(|| {
        Error::NotAuthenticated(format!("no API key is stored for profile '{name}'"))
    })?;
    Ok(Session {
        base,
        key: ApiKey::parse(&key)?,
        source,
    })
}

/// 接続先を決める。保存済みの API キーを別のサーバーへ送らないよう、
/// `REDMINE_URL` は `REDMINE_API_KEY` も指定されている場合だけ使う。
pub fn server_url(ctx: &Context, config: &Config) -> Result<BaseUrl> {
    if ctx.var("REDMINE_API_KEY").is_some()
        && let Some(url) = ctx.var("REDMINE_URL")
    {
        return BaseUrl::parse(&url);
    }
    let name = config.current_profile();
    match config.profiles.get(name) {
        Some(profile) if !profile.url.is_empty() => BaseUrl::parse(&profile.url),
        _ => Err(Error::NotAuthenticated(format!(
            "no server is configured for profile '{name}'"
        ))),
    }
}

pub fn connect(ctx: &mut Context, config: &Config) -> Result<Client> {
    let session = resolve(ctx, config)?;
    Ok(Client::new(session.base, session.key, ctx.verbose))
}

/// API キー、設定の順に保存し、最後に以前の保存先を片付ける。
/// キーは接続先の URL と組で保存するため、どこで失敗しても、設定が指す場所には
/// その URL で確かめたキーがあり、新しいキーが以前の URL へ送られることはない。
pub fn store(
    ctx: &mut Context,
    config: &mut Config,
    name: &str,
    base: &BaseUrl,
    key: &ApiKey,
    storage: AuthStorage,
    user_name: String,
) -> Result<()> {
    match storage {
        AuthStorage::Keyring => ctx.secrets.set(&account(base, name), key.expose())?,
        AuthStorage::File => {
            let mut credentials = Credentials::load(ctx)?;
            credentials.profiles.insert(
                account(base, name),
                Credential {
                    api_key: key.expose().to_owned(),
                },
            );
            credentials.save(ctx)?;
        }
    }

    let previous = config.profiles.get(name).cloned();
    let current = Profile {
        url: base.as_str().to_owned(),
        auth_storage: storage,
        user_name: Some(user_name),
        default_project: previous
            .as_ref()
            .and_then(|profile| profile.default_project.clone()),
    };
    let overwritten = previous.as_ref().is_some_and(|previous| {
        previous.auth_storage == storage
            && BaseUrl::parse(&previous.url).is_ok_and(|old| old == *base)
    });
    config.profiles.insert(name.to_owned(), current.clone());
    config.switch_profile(name)?;
    if let Err(error) = config.save(ctx) {
        // 設定から参照されないキーは logout でも消せないため、ここで取り除く。
        if !overwritten && let Err(cleanup) = forget(ctx, name, &current) {
            ctx.warn(&format!(
                "the newly stored API key could not be removed: {cleanup}"
            ))?;
        }
        return Err(error);
    }

    if !overwritten
        && let Some(previous) = previous
        && let Err(error) = forget(ctx, name, &previous)
    {
        ctx.warn(&format!(
            "the previously stored API key could not be removed: {error}"
        ))?;
    }
    Ok(())
}

/// 保存済みの API キーを削除する。削除したものがあれば `true` を返す。
pub fn forget(ctx: &Context, name: &str, profile: &Profile) -> Result<bool> {
    // キーは正しい URL と組でしか保存されないため、URL がなければ削除するものもない。
    let Ok(base) = BaseUrl::parse(&profile.url) else {
        return Ok(false);
    };
    let account = account(&base, name);
    match profile.auth_storage {
        AuthStorage::Keyring => ctx.secrets.delete(&account),
        AuthStorage::File => {
            let mut credentials = Credentials::load(ctx)?;
            let removed = credentials.profiles.remove(&account).is_some();
            if removed {
                credentials.save(ctx)?;
            }
            Ok(removed)
        }
    }
}

/// 保存先での項目名。URL を含めることで、キーを確かめた接続先に結び付ける。
fn account(base: &BaseUrl, profile: &str) -> String {
    format!("{base}|{profile}")
}
