//! ローカルの擬似 Redmine サーバーと、同じプロセス内で CLI を動かす環境。

// テストごとに別のクレートとしてビルドされ、使わない補助が残るため。
#![allow(dead_code)]

use std::cell::RefCell;
use std::collections::{BTreeMap, HashMap};
use std::fs;
use std::io::{self, BufRead, BufReader, Read, Write};
use std::net::{TcpListener, TcpStream};
use std::path::PathBuf;
use std::rc::Rc;
use std::sync::{Arc, Mutex};
use std::thread;

use redmine_cli::context::{Context, Input};
use redmine_cli::error::{Error, Result};
use redmine_cli::keystore::SecretStore;
use serde_json::{Value, json};
use tempfile::TempDir;

pub const KEY: &str = "0123456789abcdef";

#[derive(Debug, Clone)]
pub struct Request {
    pub method: String,
    /// クエリを含むパス。
    pub target: String,
    pub headers: HashMap<String, String>,
    pub body: String,
}

impl Request {
    pub fn key(&self) -> Option<&str> {
        self.headers.get("x-redmine-api-key").map(String::as_str)
    }

    pub fn json(&self) -> Value {
        serde_json::from_str(&self.body).unwrap()
    }

    pub fn path(&self) -> &str {
        self.target.split('?').next().unwrap()
    }

    pub fn query(&self, name: &str) -> Option<String> {
        url::Url::parse(&format!("http://host{}", self.target))
            .unwrap()
            .query_pairs()
            .find(|(key, _)| key == name)
            .map(|(_, value)| value.into_owned())
    }
}

pub struct Reply {
    pub status: u16,
    pub headers: Vec<(&'static str, String)>,
    pub body: Vec<u8>,
}

pub fn ok(body: Value) -> Reply {
    status(200, body)
}

pub fn status(status: u16, body: Value) -> Reply {
    bytes(status, body.to_string().into_bytes())
}

pub fn bytes(status: u16, body: Vec<u8>) -> Reply {
    Reply {
        status,
        headers: Vec::new(),
        body,
    }
}

pub fn redirect(location: String) -> Reply {
    Reply {
        status: 302,
        headers: vec![("Location", location)],
        body: Vec::new(),
    }
}

pub struct Server {
    pub origin: String,
    requests: Arc<Mutex<Vec<Request>>>,
}

impl Server {
    pub fn start(handler: impl Fn(&Request) -> Reply + Send + Sync + 'static) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        let requests = Arc::new(Mutex::new(Vec::new()));
        let recorded = Arc::clone(&requests);
        thread::spawn(move || {
            for stream in listener.incoming() {
                let mut stream = stream.unwrap();
                let request = read_request(&stream);
                let reply = handler(&request);
                recorded.lock().unwrap().push(request);
                write_reply(&mut stream, &reply);
            }
        });
        Self { origin, requests }
    }

    pub fn requests(&self) -> Vec<Request> {
        self.requests.lock().unwrap().clone()
    }

    /// 更新系の要求だけを返す。
    pub fn writes(&self) -> Vec<Request> {
        let mut requests = self.requests();
        requests.retain(|request| request.method != "GET");
        requests
    }
}

fn read_request(stream: &TcpStream) -> Request {
    let mut reader = BufReader::new(stream);
    let mut line = String::new();
    reader.read_line(&mut line).unwrap();
    let mut words = line.split_whitespace();
    let method = words.next().unwrap().to_owned();
    let target = words.next().unwrap().to_owned();
    let mut headers = HashMap::new();
    loop {
        let mut line = String::new();
        reader.read_line(&mut line).unwrap();
        let Some((name, value)) = line.trim().split_once(':') else {
            break;
        };
        headers.insert(name.to_lowercase(), value.trim().to_owned());
    }
    let length = headers
        .get("content-length")
        .map_or(0, |length| length.parse().unwrap());
    let mut body = vec![0; length];
    reader.read_exact(&mut body).unwrap();
    Request {
        method,
        target,
        headers,
        body: String::from_utf8(body).unwrap(),
    }
}

fn write_reply(stream: &mut TcpStream, reply: &Reply) {
    let mut head = format!(
        "HTTP/1.1 {} Reply\r\nConnection: close\r\nContent-Length: {}\r\n",
        reply.status,
        reply.body.len()
    );
    for (name, value) in &reply.headers {
        head.push_str(&format!("{name}: {value}\r\n"));
    }
    stream.write_all(head.as_bytes()).unwrap();
    stream.write_all(b"\r\n").unwrap();
    stream.write_all(&reply.body).unwrap();
}

/// ログインの確認に答えるだけのサーバー。
pub fn login_server() -> Server {
    Server::start(|request| match (request.path(), request.key()) {
        ("/users/current.json" | "/redmine/users/current.json", Some(KEY)) => ok(json!({
            "user": {"id": 7, "login": "jdoe", "firstname": "John", "lastname": "Doe", "api_key": KEY}
        })),
        ("/users/current.json", _) => status(401, json!({})),
        _ => status(404, json!({})),
    })
}

/// メモリ上のキーリング。`locked` の間はすべての操作が失敗する。
#[derive(Clone, Default)]
pub struct FakeKeyring {
    pub entries: Rc<RefCell<BTreeMap<String, String>>>,
    pub locked: Rc<RefCell<bool>>,
}

impl FakeKeyring {
    fn check(&self) -> Result<()> {
        if *self.locked.borrow() {
            return Err(Error::Keyring("the keyring is locked".into()));
        }
        Ok(())
    }
}

impl SecretStore for FakeKeyring {
    fn get(&self, account: &str) -> Result<Option<String>> {
        self.check()?;
        Ok(self.entries.borrow().get(account).cloned())
    }

    fn set(&self, account: &str, secret: &str) -> Result<()> {
        self.check()?;
        self.entries
            .borrow_mut()
            .insert(account.to_owned(), secret.to_owned());
        Ok(())
    }

    fn delete(&self, account: &str) -> Result<bool> {
        self.check()?;
        Ok(self.entries.borrow_mut().remove(account).is_some())
    }
}

struct ScriptedInput {
    text: Option<String>,
    lines: Vec<String>,
}

impl Input for ScriptedInput {
    fn interactive(&self) -> bool {
        self.text.is_none()
    }

    fn line(&mut self) -> io::Result<String> {
        if self.lines.is_empty() {
            return Err(io::ErrorKind::UnexpectedEof.into());
        }
        Ok(self.lines.remove(0))
    }

    fn hidden(&mut self) -> io::Result<String> {
        self.line()
    }

    fn rest(&mut self) -> io::Result<String> {
        Ok(self.text.clone().unwrap_or_default())
    }
}

#[derive(Clone, Default)]
struct Sink(Rc<RefCell<Vec<u8>>>);

impl Write for Sink {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        self.0.borrow_mut().write(bytes)
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

impl Sink {
    fn text(&self) -> String {
        String::from_utf8(self.0.borrow().clone()).unwrap()
    }
}

#[derive(Debug)]
pub struct Output {
    pub code: i32,
    pub out: String,
    pub err: String,
}

impl Output {
    pub fn json(&self) -> Value {
        assert_eq!(self.code, 0, "{}", self.err);
        serde_json::from_str(&self.out).unwrap()
    }
}

/// 専用の設定ディレクトリと偽のキーリングを持つ、利用者 1 人分の環境。
pub struct Cli {
    pub directory: TempDir,
    pub keyring: FakeKeyring,
    pub env: BTreeMap<String, String>,
}

impl Cli {
    pub fn new() -> Self {
        let directory = TempDir::new().unwrap();
        let config = directory.path().join("config");
        Self {
            env: BTreeMap::from([(
                "REDMINE_CONFIG_DIR".to_owned(),
                config.to_str().unwrap().to_owned(),
            )]),
            directory,
            keyring: FakeKeyring::default(),
        }
    }

    /// 環境変数の API キーで `server` に接続する環境。
    pub fn connected(server: &Server) -> Self {
        Self::new()
            .with_env("REDMINE_URL", &server.origin)
            .with_env("REDMINE_API_KEY", KEY)
    }

    pub fn with_env(mut self, name: &str, value: &str) -> Self {
        self.env.insert(name.to_owned(), value.to_owned());
        self
    }

    pub fn file(&self, name: &str) -> PathBuf {
        self.directory.path().join("config").join(name)
    }

    pub fn read(&self, name: &str) -> String {
        fs::read_to_string(self.file(name)).unwrap_or_default()
    }

    /// 端末なしで実行する。
    pub fn run(&self, args: &[&str]) -> Output {
        self.run_with_stdin(args, "")
    }

    pub fn run_with_stdin(&self, args: &[&str], stdin: &str) -> Output {
        self.execute(
            args,
            ScriptedInput {
                text: Some(stdin.to_owned()),
                lines: Vec::new(),
            },
        )
    }

    /// 端末から `answers` を 1 行ずつ入力したものとして実行する。
    pub fn run_answering(&self, args: &[&str], answers: &[&str]) -> Output {
        self.execute(
            args,
            ScriptedInput {
                text: None,
                lines: answers.iter().map(|line| (*line).to_owned()).collect(),
            },
        )
    }

    fn execute(&self, args: &[&str], input: ScriptedInput) -> Output {
        let (out, err) = (Sink::default(), Sink::default());
        let env = self.env.clone();
        let mut ctx = Context {
            env: Box::new(move |name| env.get(name).cloned()),
            secrets: Box::new(self.keyring.clone()),
            input: Box::new(input),
            out: Box::new(out.clone()),
            err: Box::new(err.clone()),
            color: false,
            width: None,
            verbose: false,
            active_key: None,
        };
        let args = ["redmine"].iter().chain(args).map(Into::into);
        let code = redmine_cli::run(args, &mut ctx);
        Output {
            code,
            out: out.text(),
            err: err.text(),
        }
    }
}
