//! `redmine` コマンドの実装。`main.rs` は実プロセスの `Context` を渡して `run` を呼ぶだけにし、
//! テストは偽のキーリングや入力を持つ `Context` で同じ入口を通す。

pub mod api;
pub mod auth;
mod browser;
mod cli;
mod commands;
pub mod config;
pub mod context;
pub mod error;
mod extension;
pub mod keystore;
pub mod models;
mod output;
mod private_file;
mod resolve;
mod sixel;
mod time;

use std::ffi::OsString;
use std::io::{self, ErrorKind};

use clap::{CommandFactory, Parser};

use crate::cli::{Cli, Command};
use crate::context::Context;
use crate::error::{Error, Result};

const LICENSE: &str = include_str!("../LICENSE");

/// コマンドラインを解釈して実行し、プロセスの終了コードを返す。
pub fn run(args: impl IntoIterator<Item = OsString>, ctx: &mut Context) -> i32 {
    let cli = match Cli::try_parse_from(args) {
        Ok(cli) => cli,
        Err(error) => return report_usage(&error, ctx),
    };
    ctx.verbose = cli.verbose;

    match dispatch(cli, ctx).and_then(|code| {
        ctx.out.flush()?;
        Ok(code)
    }) {
        Ok(code) => code,
        // `redmine issue list | head` のように読み手が先に閉じた場合は失敗ではない。
        Err(Error::Output(error)) if error.kind() == ErrorKind::BrokenPipe => 0,
        Err(error) => {
            // 標準エラーにも書けない場合は、終了コードだけで失敗を伝える。
            let _ = report_error(&error, ctx);
            1
        }
    }
}

fn dispatch(cli: Cli, ctx: &mut Context) -> Result<i32> {
    if cli.license {
        writeln!(ctx.out, "{}", LICENSE.trim_end())?;
        writeln!(
            ctx.out,
            "\nThird-party licenses: see THIRD-PARTY-NOTICES.txt in the release archive."
        )?;
        return Ok(0);
    }
    let Some(command) = cli.command else {
        write!(ctx.out, "{}", Cli::command().render_help())?;
        return Ok(0);
    };
    match command {
        Command::Auth { command } => commands::auth::run(command, ctx),
        Command::Issue { command } => commands::issue::run(command, ctx),
        Command::Attachment { command } => commands::attachment::run(command, ctx),
        Command::Config { command } => commands::config::run(command, ctx),
        Command::User { command } => commands::lists::users(command, ctx),
        Command::Project { command } => commands::lists::projects(command, ctx),
        Command::Status { command } => commands::lists::statuses(command, ctx),
        Command::Priority { command } => commands::lists::priorities(command, ctx),
        Command::Version { command } => commands::lists::versions(command, ctx),
        Command::Llms => commands::llms::run(ctx),
        Command::External(args) => extension::run(&args, ctx),
    }
}

fn report_usage(error: &clap::Error, ctx: &mut Context) -> i32 {
    let text = error.render();
    let (sink, color) = if error.use_stderr() {
        (&mut ctx.err, false)
    } else {
        (&mut ctx.out, ctx.color)
    };
    let written = if color {
        write!(sink, "{}", text.ansi())
    } else {
        write!(sink, "{text}")
    };
    // ヘルプの表示先が閉じていても、解釈の結果（終了コード）は変わらない。
    let _ = written.and_then(|()| sink.flush());
    error.exit_code()
}

fn report_error(error: &Error, ctx: &mut Context) -> io::Result<()> {
    ctx.out.flush()?;
    let message = ctx.diagnostic(&error.to_string());
    writeln!(ctx.err, "Error: {message}")?;
    if let Some(hint) = error.hint() {
        writeln!(ctx.err, "{hint}")?;
    }
    if ctx.verbose {
        let mut source = std::error::Error::source(error);
        while let Some(cause) = source {
            let message = ctx.diagnostic(&cause.to_string());
            writeln!(ctx.err, "Caused by: {message}")?;
            source = cause.source();
        }
    }
    ctx.err.flush()
}
