mod support;

use std::fs;

use serde_json::json;
use support::{Cli, KEY, Server, bytes, login_server, ok, redirect, status};

const LOGIN: [&str; 4] = ["auth", "login", "--with-token", "--url"];

fn login(cli: &Cli, url: &str, extra: &[&str]) -> support::Output {
    let args = [&LOGIN[..], &[url], extra].concat();
    cli.run_with_stdin(&args, &format!("{KEY}\n"))
}

#[test]
fn login_stores_the_key_in_the_keyring_only() {
    let server = login_server();
    let cli = Cli::new();
    let url = format!("{}/redmine/", server.origin);

    let output = login(&cli, &url, &["--profile", "work"]);

    assert_eq!(output.code, 0, "{}", output.err);
    let account = format!("{}/redmine|work", server.origin);
    assert_eq!(cli.keyring.entries.borrow()[&account], KEY);
    let config = cli.read("config.yml");
    assert!(config.contains("current_profile: work"), "{config}");
    assert!(config.contains("auth_storage: keyring"), "{config}");
    assert!(config.contains("user_name: jdoe"), "{config}");
    assert!(!config.contains(KEY));
    assert!(!cli.file("credentials.yml").exists());
    assert!(!output.out.contains(KEY) && !output.err.contains(KEY));
}

#[test]
fn insecure_storage_uses_credentials_yml_and_not_the_keyring() {
    let server = login_server();
    let cli = Cli::new();

    let output = login(&cli, &server.origin, &["--insecure-storage"]);

    assert_eq!(output.code, 0, "{}", output.err);
    assert!(cli.keyring.entries.borrow().is_empty());
    assert!(cli.read("credentials.yml").contains(KEY));
    assert!(cli.read("config.yml").contains("auth_storage: file"));
    assert!(!cli.read("config.yml").contains(KEY));

    let status = cli.run(&["auth", "status"]);
    assert_eq!(status.code, 0, "{}", status.err);
    assert!(status.out.contains("file"), "{}", status.out);
    assert!(status.out.contains("John Doe (jdoe)"), "{}", status.out);
}

#[cfg(unix)]
#[test]
fn credentials_yml_is_readable_only_by_its_owner() {
    use std::os::unix::fs::PermissionsExt;

    let server = login_server();
    let cli = Cli::new();
    login(&cli, &server.origin, &["--insecure-storage"]);
    let mode = cli
        .file("credentials.yml")
        .metadata()
        .unwrap()
        .permissions()
        .mode();
    assert_eq!(mode & 0o777, 0o600);
}

#[cfg(windows)]
#[test]
fn credentials_yml_is_readable_only_by_its_owner() {
    let server = login_server();
    let cli = Cli::new();
    login(&cli, &server.origin, &["--insecure-storage"]);

    let path = cli.file("credentials.yml");
    let output = std::process::Command::new("icacls")
        .arg(&path)
        .output()
        .unwrap();
    let text = String::from_utf8_lossy(&output.stdout).into_owned();
    // 1 件の許可につき 1 つの「:(」が並ぶ。継承された許可には (I) が付く。
    assert_eq!(text.matches(":(").count(), 1, "{text}");
    assert!(text.contains(":(F)"), "{text}");
    let user = std::env::var("USERNAME").unwrap();
    assert!(text.to_lowercase().contains(&user.to_lowercase()), "{text}");
}

#[test]
fn a_locked_keyring_never_falls_back_to_plain_text() {
    let server = login_server();
    let cli = Cli::new();
    *cli.keyring.locked.borrow_mut() = true;

    let output = login(&cli, &server.origin, &[]);
    assert_eq!(output.code, 1);
    assert!(output.err.contains("keyring"), "{}", output.err);
    assert!(output.err.contains("--insecure-storage"), "{}", output.err);
    assert!(!cli.file("credentials.yml").exists());
    assert!(!cli.file("config.yml").exists());

    // 平文のキーが別に残っていても、keyring のプロファイルでは使わない。
    *cli.keyring.locked.borrow_mut() = false;
    login(&cli, &server.origin, &[]);
    fs::write(
        cli.file("credentials.yml"),
        format!(
            "profiles:\n  {}|default:\n    api_key: {KEY}\n",
            server.origin
        ),
    )
    .unwrap();
    *cli.keyring.locked.borrow_mut() = true;
    assert_eq!(cli.run(&["auth", "status"]).code, 1);
}

#[test]
fn the_environment_key_wins_and_is_not_persisted() {
    let server = Server::start(|request| {
        ok(serde_json::json!({"user": {"id": 1, "login": request.key().unwrap()}}))
    });
    let mut cli = Cli::new();
    assert_eq!(login(&cli, &server.origin, &[]).code, 0);
    assert!(cli.run(&["auth", "status"]).out.contains(KEY));

    cli = cli.with_env("REDMINE_API_KEY", "from-environment");
    // キーリングが使えなくても、環境変数があれば参照しない。
    *cli.keyring.locked.borrow_mut() = true;
    let status = cli.run(&["auth", "status"]);
    assert_eq!(status.code, 0, "{}", status.err);
    assert!(status.out.contains("env"), "{}", status.out);
    assert!(status.out.contains("from-environment"), "{}", status.out);
    assert!(!cli.read("config.yml").contains("from-environment"));
}

#[test]
fn redmine_url_is_ignored_without_an_environment_key() {
    let (server, other) = (login_server(), login_server());
    let cli = Cli::new().with_env("REDMINE_URL", &other.origin);
    login(&cli, &server.origin, &[]);
    assert_eq!(cli.run(&["auth", "status"]).code, 0);
    assert!(other.requests().is_empty());
}

#[test]
fn a_missing_key_exits_with_1_and_explains_on_stderr() {
    let output = Cli::new().run(&["issue", "list"]);
    assert_eq!(output.code, 1);
    assert!(output.out.is_empty());
    assert!(output.err.contains("redmine auth login"), "{}", output.err);
}

#[test]
fn a_rejected_key_is_not_saved() {
    let server = login_server();
    let cli = Cli::new();
    let args = [&LOGIN[..], &[server.origin.as_str()]].concat();
    let output = cli.run_with_stdin(&args, "wrong");
    assert_eq!(output.code, 1);
    assert!(
        output.err.contains("authentication failed"),
        "{}",
        output.err
    );
    assert!(cli.keyring.entries.borrow().is_empty());
    assert!(!cli.file("config.yml").exists());
}

#[test]
fn login_prompts_for_the_url_and_a_hidden_key() {
    let server = login_server();
    let cli = Cli::new();
    let output = cli.run_answering(&["auth", "login"], &[&server.origin, KEY]);
    assert_eq!(output.code, 0, "{}", output.err);
    assert!(!output.err.contains(KEY) && !output.out.contains(KEY));
    assert_eq!(cli.keyring.entries.borrow().len(), 1);
}

#[test]
fn switching_the_storage_removes_the_previous_copy() {
    let server = login_server();
    let cli = Cli::new();
    login(&cli, &server.origin, &[]);
    login(&cli, &server.origin, &["--insecure-storage"]);
    assert!(cli.keyring.entries.borrow().is_empty());
    login(&cli, &server.origin, &[]);
    assert_eq!(cli.keyring.entries.borrow().len(), 1);
    assert!(!cli.file("credentials.yml").exists());
}

#[test]
fn logout_deletes_credentials_yml_with_its_last_key() {
    let server = login_server();
    let cli = Cli::new();
    for name in ["a", "b"] {
        login(
            &cli,
            &server.origin,
            &["--profile", name, "--insecure-storage"],
        );
    }

    assert_eq!(cli.run(&["auth", "logout", "--profile", "a"]).code, 0);
    let credentials = cli.read("credentials.yml");
    assert!(!credentials.contains("|a"), "{credentials}");
    assert!(credentials.contains("|b"), "{credentials}");

    assert_eq!(cli.run(&["auth", "logout", "--profile", "b"]).code, 0);
    assert!(!cli.file("credentials.yml").exists());
    // ファイルがなくなった後も、繰り返しの logout と再ログインができる。
    assert_eq!(cli.run(&["auth", "logout", "--profile", "b"]).code, 0);
    assert_eq!(login(&cli, &server.origin, &["--insecure-storage"]).code, 0);
}

#[test]
fn logout_removes_only_the_named_profile() {
    let server = login_server();
    let cli = Cli::new();
    login(
        &cli,
        &server.origin,
        &["--profile", "a", "--insecure-storage"],
    );
    login(&cli, &server.origin, &["--profile", "b"]);

    assert_eq!(cli.run(&["auth", "logout", "--profile", "a"]).code, 0);
    assert!(!cli.read("credentials.yml").contains(KEY));
    assert_eq!(cli.run(&["auth", "status"]).code, 0);

    assert_eq!(cli.run(&["auth", "logout"]).code, 0);
    assert!(cli.keyring.entries.borrow().is_empty());
    assert_eq!(cli.run(&["auth", "status"]).code, 1);
    // 繰り返しても失敗しない。
    assert_eq!(cli.run(&["auth", "logout"]).code, 0);
}

#[test]
fn api_requests_never_follow_a_redirect_to_another_origin() {
    let target = Server::start(|_| ok(json!({"user": {"id": 1, "login": "x"}, "issues": []})));
    // 転送先の URL にキーが含まれる場合は、ヘッダーを外すだけでは漏れを防げない。
    for query in [String::new(), format!("?key={KEY}")] {
        let location = format!("{}/moved{query}", target.origin);
        let server = Server::start(move |_| redirect(location.clone()));
        for args in [&["auth", "status"][..], &["issue", "list"]] {
            let output = Cli::connected(&server).run(args);
            assert_eq!(output.code, 1, "{args:?}: {}", output.out);
            assert!(output.err.contains("redirected"), "{}", output.err);
            assert!(!output.err.contains(KEY), "{}", output.err);
        }
        assert_eq!(server.requests().len(), 2);
    }
    assert!(target.requests().is_empty(), "{:?}", target.requests());
}

#[test]
fn login_is_not_verified_through_a_redirect() {
    // キーを確かめずに成功を返す転送先。
    let target = Server::start(|_| ok(json!({"user": {"id": 1, "login": "anyone"}})));
    let elsewhere = format!("{}/users/current.json", target.origin);
    for location in [elsewhere, "/public.json".to_owned()] {
        let server = Server::start(move |request| match request.path() {
            "/public.json" => ok(json!({"user": {"id": 1, "login": "anyone"}})),
            _ => redirect(location.clone()),
        });
        for storage in [&[][..], &["--insecure-storage"]] {
            let cli = Cli::new();
            let output = login(&cli, &server.origin, storage);
            assert_eq!(output.code, 1);
            assert!(output.err.contains("redirected"), "{}", output.err);
            assert!(cli.keyring.entries.borrow().is_empty());
            assert!(!cli.file("credentials.yml").exists());
            assert!(!cli.file("config.yml").exists());
        }
        assert_eq!(server.requests().len(), 2);
    }
    assert!(target.requests().is_empty());
}

#[test]
fn a_failed_config_write_keeps_the_previous_login() {
    const NEW_KEY: &str = "fedcba9876543210";
    for storage in [&[][..], &["--insecure-storage"]] {
        let old = login_server();
        let new = Server::start(|_| ok(json!({"user": {"id": 1, "login": "new"}})));
        let cli = Cli::new();
        assert_eq!(login(&cli, &old.origin, storage).code, 0);

        // 一時ファイルと同じ名前のディレクトリを置き、config.yml の書き込みだけを失敗させる。
        fs::create_dir(cli.file(&format!("config.{}.tmp", std::process::id()))).unwrap();
        let args = [&LOGIN[..], &[&new.origin], storage].concat();
        let output = cli.run_with_stdin(&args, NEW_KEY);
        assert_eq!(output.code, 1);
        assert!(output.err.contains("config.yml"), "{}", output.err);

        assert!(!cli.read("credentials.yml").contains(NEW_KEY));
        assert!(!cli.keyring.entries.borrow().values().any(|k| k == NEW_KEY));
        let status = cli.run(&["auth", "status"]);
        assert_eq!(status.code, 0, "{}", status.err);
        assert!(old.requests().iter().all(|r| r.key() == Some(KEY)));
        assert_eq!(new.requests().len(), 1);
    }
}

#[test]
fn a_plaintext_key_is_not_used_for_another_url() {
    let (server, other) = (login_server(), login_server());
    let cli = Cli::new();
    login(&cli, &server.origin, &["--insecure-storage"]);
    let config = cli.read("config.yml");
    fs::write(
        cli.file("config.yml"),
        config.replace(&server.origin, &other.origin),
    )
    .unwrap();

    let output = cli.run(&["auth", "status"]);
    assert_eq!(output.code, 1);
    assert!(output.err.contains("redmine auth login"), "{}", output.err);

    // URL と結び付いていない項目も使わない。
    fs::write(
        cli.file("credentials.yml"),
        format!("profiles:\n  default:\n    api_key: {KEY}\n"),
    )
    .unwrap();
    assert_eq!(cli.run(&["auth", "status"]).code, 1);
    assert!(other.requests().is_empty());
}

#[test]
fn changing_the_url_removes_the_previous_plaintext_key() {
    let (first, second) = (login_server(), login_server());
    let cli = Cli::new();
    login(&cli, &first.origin, &["--insecure-storage"]);
    login(&cli, &second.origin, &["--insecure-storage"]);
    let credentials = cli.read("credentials.yml");
    assert!(!credentials.contains(&first.origin), "{credentials}");
    assert!(credentials.contains(&second.origin), "{credentials}");
}

#[test]
fn a_key_echoed_by_the_server_is_redacted_from_errors() {
    // (サーバーの応答, エラーに伏せ字が現れるか)
    let replies: [(fn() -> support::Reply, bool); 5] = [
        (
            || status(422, json!({"errors": [format!("bad key {KEY}")]})),
            true,
        ),
        // 制御文字を除いた後にキーになる文字列。
        (
            || status(422, json!({"errors": [KEY.replace("89", "8\u{1}9")]})),
            true,
        ),
        // 型の誤りを示す serde のメッセージは、受け取った値を引用する。
        (|| ok(json!({ "user": KEY })), true),
        (|| redirect(format!("https://r.example/?key={KEY}")), true),
        (
            || bytes(500, format!("raw error text {KEY}").into_bytes()),
            false,
        ),
    ];
    for (reply, shown) in replies {
        let server = Server::start(move |_| reply());
        let args = [&LOGIN[..], &[&server.origin, "--verbose"]].concat();
        let output = Cli::new().run_with_stdin(&args, KEY);
        assert_eq!(output.code, 1);
        assert!(!output.out.contains(KEY), "{}", output.out);
        assert!(!output.err.contains(KEY), "{}", output.err);
        assert_eq!(output.err.contains("[REDACTED]"), shown, "{}", output.err);
    }
}
