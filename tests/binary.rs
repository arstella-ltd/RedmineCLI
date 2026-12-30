//! 実際の実行ファイルを起動して確かめる。

mod support;

use std::path::Path;
use std::process::{Command, Output};

use serde_json::json;
use support::{KEY, Server, bytes, ok, redirect, status};
use tempfile::TempDir;

fn redmine(server: Option<&Server>, config: &TempDir) -> Command {
    let mut command = Command::new(env!("CARGO_BIN_EXE_redmine"));
    command
        .env("REDMINE_CONFIG_DIR", config.path())
        .env_remove("REDMINE_API_KEY")
        .env_remove("REDMINE_URL");
    if let Some(server) = server {
        command
            .env("REDMINE_URL", &server.origin)
            .env("REDMINE_API_KEY", KEY);
    }
    command
}

fn text(output: &Output) -> (String, String) {
    (
        String::from_utf8(output.stdout.clone()).unwrap(),
        String::from_utf8(output.stderr.clone()).unwrap(),
    )
}

#[test]
fn extension_receives_arguments_and_environment_unchanged() {
    // このテストだけを実行したときも動くよう、標準ライブラリだけの例をここでビルドする。
    let extensions = TempDir::new().unwrap();
    let program = format!("redmine-example{}", std::env::consts::EXE_SUFFIX);
    let built = Command::new("rustc")
        .args(["--edition", "2024", "-o"])
        .arg(extensions.path().join(program))
        .arg(Path::new(env!("CARGO_MANIFEST_DIR")).join("examples/redmine-example.rs"))
        .status()
        .unwrap();
    assert!(built.success());
    let config = TempDir::new().unwrap();
    std::fs::write(
        config.path().join("config.yml"),
        "profiles:\n  default:\n    url: https://unused.example\n    user_name: jdoe\n    default_project: demo\ntime_format: utc\n",
    )
    .unwrap();
    let server = Server::start(|_| ok(json!({})));
    let args = [
        "a b",
        "",
        "say \"hi\"",
        "%PATH%",
        "tail\\",
        "--help",
        "fail",
    ];
    let output = redmine(Some(&server), &config)
        .arg("example")
        .args(args)
        .env("PATH", extensions.path())
        .output()
        .unwrap();
    let (out, err) = text(&output);
    assert_eq!(output.status.code(), Some(3), "{out}{err}");
    for expected in [
        format!("args={args:?}"),
        format!("REDMINE_URL={}", server.origin),
        "REDMINE_USER=jdoe".to_owned(),
        "REDMINE_PROJECT=demo".to_owned(),
        "REDMINE_TIME_FORMAT=utc".to_owned(),
        "REDMINE_OUTPUT_FORMAT=table".to_owned(),
        format!("REDMINE_CONFIG_DIR={}", config.path().display()),
        format!("REDMINE_API_KEY length={}", KEY.len()),
    ] {
        assert!(out.contains(&expected), "missing {expected} in {out}");
    }
}

#[test]
fn an_unknown_command_fails() {
    let output = redmine(None, &TempDir::new().unwrap())
        .arg("no-such-command")
        .output()
        .unwrap();
    assert_eq!(output.status.code(), Some(1));
    assert!(
        text(&output)
            .1
            .contains("unknown command 'no-such-command'")
    );
}

#[test]
fn verbose_shows_requests_but_never_the_key() {
    let server = Server::start(|_| ok(json!({"issues": [], "total_count": 0})));
    let output = redmine(Some(&server), &TempDir::new().unwrap())
        .args(["issue", "list", "--verbose"])
        .output()
        .unwrap();
    let (out, err) = text(&output);
    assert!(err.contains("> GET http://"), "{err}");
    assert!(!out.contains(KEY) && !err.contains(KEY));
}

#[test]
fn a_key_echoed_by_the_server_never_reaches_the_terminal() {
    // `/issues.json` は、キーを含む URL への転送を経て、キーを含むエラーで終わる。
    let server = Server::start(|request| match request.path() {
        "/issues.json" => redirect(format!("/echo.json?key={KEY}")),
        "/echo.json" => status(422, json!({"errors": [format!("bad key {KEY}")]})),
        "/projects.json" => bytes(500, format!("raw error text {KEY}").into_bytes()),
        _ => redirect(format!("/again?key={KEY}")),
    });
    for (args, expected) in [
        (&["issue", "list"][..], "bad key [REDACTED]"),
        (&["issue", "list"], "/echo.json?key=[REDACTED]"),
        (&["project", "list"], "HTTP 500"),
        (&["status", "list"], "too many redirects"),
        (
            &["issue", "comment", "1", "-m", "x"],
            "/again?key=[REDACTED]",
        ),
    ] {
        let output = redmine(Some(&server), &TempDir::new().unwrap())
            .args(args)
            .arg("--verbose")
            .output()
            .unwrap();
        let (out, err) = text(&output);
        assert_eq!(output.status.code(), Some(1), "{args:?}: {out}{err}");
        assert!(err.contains(expected), "{args:?}: {err}");
        assert!(!out.contains(KEY) && !err.contains(KEY), "{out}{err}");
    }
}

#[test]
fn root_flags_and_reference_print_to_stdout() {
    let config = TempDir::new().unwrap();
    for (args, expected) in [
        (vec!["--version"], env!("CARGO_PKG_VERSION")),
        (vec!["--help"], "Usage: redmine"),
        (vec![], "Usage: redmine"),
        (vec!["--license"], "MIT License"),
        (vec!["llms"], "### `redmine issue edit`"),
    ] {
        let output = redmine(None, &config).args(&args).output().unwrap();
        assert_eq!(output.status.code(), Some(0));
        assert!(text(&output).0.contains(expected), "{args:?}");
    }
}
