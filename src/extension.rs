//! `redmine <name>` を外部コマンド `redmine-<name>` へ渡す。

use std::env;
use std::ffi::OsString;
use std::path::{Path, PathBuf};
use std::process::Command;

use crate::auth;
use crate::config::{self, Config};
use crate::context::Context;
use crate::error::{Error, Result};

pub fn run(args: &[OsString], ctx: &mut Context) -> Result<i32> {
    let (name, args) = args
        .split_first()
        .expect("clap passes the subcommand name first");
    let name = name.to_string_lossy();
    let Some(program) = find(&name, &search_directories(ctx)) else {
        return Err(Error::invalid(format!(
            "unknown command '{name}' (no 'redmine-{name}' extension was found); see 'redmine --help'"
        )));
    };

    let config = Config::load(ctx)?;
    let mut command = Command::new(&program);
    command
        .args(args)
        .env("REDMINE_CONFIG_DIR", config::directory(ctx)?)
        .env("REDMINE_TIME_FORMAT", config.time_format.to_string())
        .env("REDMINE_OUTPUT_FORMAT", config.output_format.to_string());
    if let Ok(url) = auth::server_url(ctx, &config) {
        command.env("REDMINE_URL", url.as_str());
    }
    match auth::resolve(ctx, &config) {
        Ok(session) => {
            command.env("REDMINE_API_KEY", session.key.expose());
        }
        // API を使わない拡張は、ログイン前でも動かせる。
        Err(Error::NotAuthenticated(_)) => {}
        Err(error) => ctx.warn(&format!(
            "running '{name}' without REDMINE_API_KEY: {error}"
        ))?,
    }
    if let Some(profile) = config.profiles.get(config.current_profile()) {
        if let Some(user) = &profile.user_name {
            command.env("REDMINE_USER", user);
        }
        if let Some(project) = &profile.default_project {
            command.env("REDMINE_PROJECT", project);
        }
    }

    ctx.out.flush()?;
    let status = command
        .status()
        .map_err(Error::io(format!("could not run {}", program.display())))?;
    // シグナルで終了した場合は終了コードがない。
    Ok(status.code().unwrap_or(1))
}

fn search_directories(ctx: &Context) -> Vec<PathBuf> {
    let user = if cfg!(windows) {
        ctx.var("LOCALAPPDATA")
            .map(|base| Path::new(&base).join("redmine").join("extensions"))
    } else {
        ctx.var("HOME")
            .map(|home| Path::new(&home).join(".local/share/redmine/extensions"))
    };
    let beside_binary = env::current_exe()
        .ok()
        .and_then(|path| path.parent().map(Path::to_path_buf));
    let path = ctx.var("PATH").unwrap_or_default();
    user.into_iter()
        .chain(beside_binary)
        // PATH の空の要素はカレントディレクトリを指すため、実行対象から外す。
        .chain(env::split_paths(&path).filter(|directory| directory.is_absolute()))
        .collect()
}

fn find(name: &str, directories: &[PathBuf]) -> Option<PathBuf> {
    if name.contains(['/', '\\', ':']) {
        return None;
    }
    let suffixes: &[&str] = if cfg!(windows) {
        &[".exe", ".cmd", ".bat"]
    } else {
        &["", ".sh"]
    };
    directories
        .iter()
        .flat_map(|directory| {
            suffixes
                .iter()
                .map(move |suffix| directory.join(format!("redmine-{name}{suffix}")))
        })
        .find(|path| is_executable(path))
}

#[cfg(unix)]
fn is_executable(path: &Path) -> bool {
    use std::os::unix::fs::PermissionsExt;

    path.metadata()
        .is_ok_and(|metadata| metadata.is_file() && metadata.permissions().mode() & 0o111 != 0)
}

#[cfg(not(unix))]
fn is_executable(path: &Path) -> bool {
    path.is_file()
}
