use std::io::{self, BufRead, IsTerminal, Read, Write};

use crate::auth::ApiKey;
use crate::error::{Error, Result};
use crate::keystore::{OsKeyring, SecretStore};
use crate::output;

/// 対話入力。端末がないときに待ち続けないよう、利用側は `interactive` を先に確認する。
pub trait Input {
    fn interactive(&self) -> bool;
    fn line(&mut self) -> io::Result<String>;
    fn hidden(&mut self) -> io::Result<String>;
    fn rest(&mut self) -> io::Result<String>;
}

/// 環境変数を名前で引く関数。
type Environment = Box<dyn Fn(&str) -> Option<String>>;

/// コマンドが触れるプロセス外の資源。
pub struct Context {
    pub env: Environment,
    pub secrets: Box<dyn SecretStore>,
    pub input: Box<dyn Input>,
    pub out: Box<dyn Write>,
    pub err: Box<dyn Write>,
    pub color: bool,
    /// 表を折り返す幅。出力先が端末でなければ `None` で、折り返さない。
    pub width: Option<u16>,
    pub verbose: bool,
    /// 使用中の API キー。エラーや警告にサーバーの応答が混ざっても表示しないために持つ。
    pub active_key: Option<ApiKey>,
}

impl Context {
    pub fn from_process() -> Self {
        #[cfg(windows)]
        let ansi = anstyle_query::windows::enable_ansi_colors().unwrap_or(false);
        #[cfg(not(windows))]
        let ansi = anstyle_query::term_supports_color();

        let stdout = io::stdout();
        let terminal = stdout.is_terminal();
        Self {
            env: Box::new(|name| std::env::var(name).ok()),
            secrets: Box::new(OsKeyring),
            input: Box::new(Stdin),
            color: terminal && ansi && !anstyle_query::no_color(),
            width: terminal
                .then(terminal_size::terminal_size)
                .flatten()
                .map(|(width, _)| width.0),
            out: Box::new(io::BufWriter::new(stdout)),
            err: Box::new(io::stderr()),
            verbose: false,
            active_key: None,
        }
    }

    /// 空文字の環境変数は未設定として扱う。
    pub fn var(&self, name: &str) -> Option<String> {
        (self.env)(name).filter(|value| !value.is_empty())
    }

    pub fn warn(&mut self, message: &str) -> Result<()> {
        let message = self.diagnostic(message);
        Ok(writeln!(self.err, "Warning: {message}")?)
    }

    /// 端末に出せるエラーや警告の文面。制御文字を除くとキーが現れることがあるため、伏せるのは最後にする。
    pub fn diagnostic(&self, message: &str) -> String {
        let text = output::clean(message);
        match &self.active_key {
            Some(key) => key.redact(&text),
            None => text,
        }
    }

    pub fn prompt(&mut self, label: &str) -> Result<String> {
        self.show_prompt(label)?;
        let line = self
            .input
            .line()
            .map_err(Error::io("could not read input"))?;
        Ok(line.trim().to_owned())
    }

    pub fn prompt_hidden(&mut self, label: &str) -> Result<String> {
        self.show_prompt(label)?;
        let line = self
            .input
            .hidden()
            .map_err(Error::io("could not read input"))?;
        Ok(line.trim().to_owned())
    }

    fn show_prompt(&mut self, label: &str) -> Result<()> {
        self.out.flush()?;
        write!(self.err, "{label}: ")?;
        Ok(self.err.flush()?)
    }
}

struct Stdin;

impl Input for Stdin {
    fn interactive(&self) -> bool {
        io::stdin().is_terminal()
    }

    fn line(&mut self) -> io::Result<String> {
        let mut line = String::new();
        if io::stdin().lock().read_line(&mut line)? == 0 {
            return Err(io::ErrorKind::UnexpectedEof.into());
        }
        Ok(line)
    }

    fn hidden(&mut self) -> io::Result<String> {
        rpassword::read_password()
    }

    fn rest(&mut self) -> io::Result<String> {
        let mut text = String::new();
        io::stdin().lock().read_to_string(&mut text)?;
        Ok(text)
    }
}
