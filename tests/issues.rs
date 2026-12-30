mod support;

use std::fs;

use serde_json::{Value, json};
use support::{Cli, KEY, Reply, Request, Server, bytes, ok, redirect, status};

fn issue(id: u32, status: Value) -> Value {
    json!({
        "id": id,
        "subject": format!("日本語の件名 {id} {}", "long ".repeat(40)),
        "project": {"id": 5, "name": "Demo"},
        "status": status,
        "priority": {"id": 2, "name": "Normal"},
        "assigned_to": {"id": 7, "name": "John Doe"},
        "updated_on": "2026-01-02T03:04:05Z",
        "custom_fields": [{"id": 1, "name": "Area", "value": "UI"}],
        "attachments": [
            {"id": 31, "filename": "../a.txt", "filesize": 5, "content_type": "text/plain",
             "content_url": "https://elsewhere.example/attachments/download/31/a.txt"},
            {"id": 32, "filename": "shot.png", "filesize": 9, "content_type": "image/png"}
        ],
        "description": "# Title\n!shot.png!",
        "journals": [
            {"id": 1, "user": {"id": 7, "name": "John Doe"}, "notes": "first comment",
             "created_on": "2026-01-01T00:00:00Z", "details": []},
            {"id": 2, "user": {"id": 7, "name": "John Doe"}, "notes": "",
             "created_on": "2026-01-02T00:00:00Z",
             "details": [{"property": "attr", "name": "status_id", "old_value": "1", "new_value": "2"}]},
            {"id": 3, "user": {"id": 7, "name": "John Doe"}, "notes": "second comment",
             "created_on": "2026-01-03T00:00:00Z", "details": []}
        ]
    })
}

fn png() -> Vec<u8> {
    let mut bytes = std::io::Cursor::new(Vec::new());
    image::RgbaImage::from_pixel(8, 6, image::Rgba([0, 0, 255, 255]))
        .write_to(&mut bytes, image::ImageFormat::Png)
        .unwrap();
    bytes.into_inner()
}

fn handle(request: &Request) -> Reply {
    let new = json!({"id": 1, "name": "New", "is_closed": false});
    let closed = json!({"id": 5, "name": "Closed", "is_closed": true});
    match (request.method.as_str(), request.path()) {
        ("PUT", "/issues/12.json") => status(422, json!({"errors": ["Subject is too long"]})),
        ("PUT", _) => bytes(204, Vec::new()),
        ("POST", "/issues.json") => status(201, json!({"issue": issue(99, new)})),
        (_, "/issues.json") => ok(json!({
            "issues": [issue(1, new.clone()), issue(2, new)],
            "total_count": 2, "offset": 0, "limit": 30
        })),
        (_, "/issues/404.json") => status(404, json!({})),
        (_, "/issues/3.json") => ok(json!({"issue": issue(3, closed)})),
        (_, path) if path.starts_with("/issues/") => ok(json!({"issue": issue(1, new)})),
        (_, "/users/current.json") => ok(json!({"user": {"id": 7, "login": "jdoe"}})),
        (_, "/users.json") => ok(json!({"users": [
            {"id": 7, "login": "jdoe", "firstname": "John", "lastname": "Doe"},
            {"id": 8, "login": "twin1", "firstname": "Same", "lastname": "Name"},
            {"id": 9, "login": "twin2", "firstname": "Same", "lastname": "Name"}
        ], "total_count": 3})),
        (_, "/projects.json") => ok(json!({"projects": [
            {"id": 5, "name": "デモ", "identifier": "demo"}
        ], "total_count": 1})),
        (_, "/projects/5/versions.json") => ok(
            json!({"versions": [{"id": 21, "name": "v1.0", "status": "open"}], "total_count": 1}),
        ),
        (_, "/issue_statuses.json") => ok(json!({"issue_statuses": [new, closed]})),
        (_, "/trackers.json") => ok(json!({"trackers": [{"id": 3, "name": "Bug"}]})),
        (_, "/enumerations/issue_priorities.json") => {
            ok(json!({"issue_priorities": [{"id": 4, "name": "High"}]}))
        }
        (_, "/search.json" | "/projects/5/search.json") => ok(json!({
            "results": [{"id": 1, "title": "Bug #1", "type": "issue"},
                        {"id": 2, "title": "Bug #2", "type": "issue-closed"}],
            "total_count": 2
        })),
        (_, "/attachments/31.json") => ok(json!({"attachment": {
            "id": 31, "filename": "a.txt", "filesize": 5, "content_type": "text/plain"}})),
        (_, "/attachments/download/31") => bytes(200, b"hello".to_vec()),
        (_, "/attachments/download/32") => bytes(200, png()),
        _ => status(404, json!({})),
    }
}

fn connected() -> (Server, Cli) {
    let server = Server::start(handle);
    let cli = Cli::connected(&server);
    (server, cli)
}

fn update_sent(args: &[&str]) -> Value {
    let (server, cli) = connected();
    let output = cli.run(args);
    assert_eq!(output.code, 0, "{}", output.err);
    let writes = server.writes();
    assert_eq!(writes.len(), 1);
    assert_eq!(writes[0].path(), "/issues/1.json");
    writes[0].json()["issue"].clone()
}

#[test]
fn edit_sends_only_the_given_fields() {
    assert_eq!(
        update_sent(&["issue", "edit", "1", "--subject", "New"]),
        json!({"subject": "New"})
    );
    assert_eq!(
        update_sent(&[
            "issue",
            "edit",
            "1",
            "--assignee",
            "",
            "--version",
            "",
            "--description",
            ""
        ]),
        json!({"assigned_to_id": "", "fixed_version_id": "", "description": ""})
    );
    assert_eq!(
        update_sent(&[
            "issue",
            "edit",
            "1",
            "--assignee",
            "@me",
            "--version",
            "V1.0",
            "--status",
            "closed",
            "--priority",
            "high",
            "--done-ratio",
            "50",
            "--notes",
            "why"
        ]),
        json!({
            "assigned_to_id": 7, "fixed_version_id": 21, "status_id": 5,
            "priority_id": 4, "done_ratio": 50, "notes": "why"
        })
    );
}

#[test]
fn csharp_option_names_still_work() {
    assert_eq!(
        update_sent(&[
            "issue",
            "edit",
            "1",
            "--title",
            "New",
            "--add-assignee",
            "jdoe"
        ]),
        json!({"subject": "New", "assigned_to_id": 7})
    );
    assert_eq!(
        update_sent(&["issue", "edit", "1", "--remove-assignee"]),
        json!({"assigned_to_id": ""})
    );
}

#[test]
fn edit_reads_the_description_from_stdin() {
    let (server, cli) = connected();
    let output = cli.run_with_stdin(&["issue", "edit", "1", "-D", "-"], "本文\n");
    assert_eq!(output.code, 0, "{}", output.err);
    assert_eq!(
        server.writes()[0].json(),
        json!({"issue": {"description": "本文\n"}})
    );
}

#[test]
fn edit_without_options_asks_on_a_terminal_and_fails_otherwise() {
    let (server, cli) = connected();
    assert_eq!(cli.run(&["issue", "edit", "1"]).code, 1);
    assert!(server.writes().is_empty());

    let output = cli.run_answering(&["issue", "edit", "1"], &["", "-", "80"]);
    assert_eq!(output.code, 0, "{}", output.err);
    assert_eq!(
        server.writes()[0].json(),
        json!({"issue": {"assigned_to_id": "", "done_ratio": 80}})
    );
}

#[test]
fn edit_reports_server_validation_errors() {
    let (_server, cli) = connected();
    let output = cli.run(&["issue", "edit", "12", "--subject", "x"]);
    assert_eq!(output.code, 1);
    assert!(output.err.contains("Subject is too long"), "{}", output.err);
}

#[test]
fn an_ambiguous_name_is_rejected() {
    let (server, cli) = connected();
    let output = cli.run(&["issue", "edit", "1", "--assignee", "Same Name"]);
    assert_eq!(output.code, 1);
    assert!(output.err.contains("8, 9"), "{}", output.err);
    assert!(server.writes().is_empty());
}

#[test]
fn updates_are_not_redirected() {
    let server = Server::start(|_| redirect("https://redmine.example/".into()));
    let output = Cli::connected(&server).run(&["issue", "comment", "1", "-m", "x"]);
    assert_eq!(output.code, 1);
    assert!(
        output.err.contains("https://redmine.example/"),
        "{}",
        output.err
    );
}

#[test]
fn list_translates_filters() {
    let (server, cli) = connected();
    let output = cli.run(&[
        "issue",
        "ls",
        "--assignee",
        "@me",
        "--author",
        "jdoe",
        "--status",
        "all",
        "--project",
        "デモ",
        "--priority",
        "High",
        "--version",
        "v1.0",
        "--sort",
        "updated_on:desc",
        "--limit",
        "10",
        "--offset",
        "20",
        "--json",
    ]);
    assert_eq!(output.json().as_array().unwrap().len(), 2);
    let requests = server.requests();
    let request = requests.last().unwrap();
    assert_eq!(request.path(), "/issues.json");
    for (name, expected) in [
        ("assigned_to_id", "me"),
        ("author_id", "7"),
        ("status_id", "*"),
        ("project_id", "5"),
        ("priority_id", "4"),
        ("fixed_version_id", "21"),
        ("sort", "updated_on:desc"),
        ("limit", "10"),
        ("offset", "20"),
    ] {
        assert_eq!(request.query(name).as_deref(), Some(expected), "{name}");
    }
}

#[test]
fn list_defaults_to_open_issues_and_the_configured_page_size() {
    let (server, cli) = connected();
    cli.run(&["issue", "list"]);
    assert_eq!(cli.run(&["config", "set", "page_size", "50"]).code, 0);
    cli.run(&["issue", "list"]);
    let requests = server.requests();
    assert_eq!(requests[0].query("status_id").as_deref(), Some("open"));
    assert_eq!(requests[0].query("limit").as_deref(), Some("30"));
    assert_eq!(requests[1].query("limit").as_deref(), Some("50"));
}

#[test]
fn list_reads_as_many_pages_as_the_limit_needs() {
    let server = Server::start(|request| {
        let number = |name| request.query(name).map_or(0, |v| v.parse::<u32>().unwrap());
        let (offset, limit) = (number("offset"), number("limit"));
        let page: Vec<Value> = (offset..(offset + limit).min(230))
            .map(|id| json!({"id": id + 1, "subject": "s"}))
            .collect();
        ok(json!({"issues": page, "total_count": 230}))
    });
    let cli = Cli::connected(&server);
    let count = |limit| {
        cli.run(&["issue", "list", "--json", "--limit", limit])
            .json()
            .as_array()
            .unwrap()
            .len()
    };
    assert_eq!(count("150"), 150);
    assert_eq!(count("500"), 230);
    assert_eq!(server.requests().len(), 2 + 3);
}

#[test]
fn search_combines_with_the_other_filters() {
    let (server, cli) = connected();
    let output = cli.run(&[
        "issue",
        "list",
        "--search",
        "crash & burn",
        "-a",
        "@me",
        "--json",
    ]);
    assert_eq!(output.json().as_array().unwrap().len(), 2);
    let requests = server.requests();
    assert_eq!(requests[0].query("q").as_deref(), Some("crash & burn"));
    assert_eq!(requests[1].query("issue_id").as_deref(), Some("1,2"));
    assert_eq!(requests[1].query("assigned_to_id").as_deref(), Some("me"));
    assert_eq!(requests[1].query("status_id").as_deref(), Some("*"));
}

#[test]
fn json_is_valid_unwrapped_and_keeps_unknown_fields() {
    let (_server, cli) = connected();
    let output = cli.run(&["issue", "view", "1", "--json"]);
    let value = output.json();
    assert_eq!(value["custom_fields"][0]["value"], "UI");
    // 長い件名が途中で改行されていない。
    assert!(output.out.lines().any(|line| line.len() > 200));
    assert!(!output.out.contains(KEY));
}

#[test]
fn view_shows_the_latest_comment_unless_all_are_requested() {
    let (_server, cli) = connected();
    let brief = cli.run(&["issue", "view", "1"]);
    assert_eq!(brief.code, 0, "{}", brief.err);
    assert!(brief.out.contains("second comment"));
    assert!(!brief.out.contains("first comment"));
    assert!(
        brief.out.contains("Not showing 1 comment "),
        "{}",
        brief.out
    );
    assert!(brief.out.contains("Changed status_id from '1' to '2'"));
    assert!(brief.out.contains("Use --image"), "{}", brief.out);

    let full = cli.run(&["issue", "view", "1", "--comments"]);
    assert!(full.out.contains("first comment") && full.out.contains("second comment"));
}

#[test]
fn view_draws_referenced_images_as_sixel() {
    let (_server, cli) = connected();
    let output = cli.run(&["issue", "view", "1", "--image"]);
    assert!(
        output.out.contains("\x1bP0;1;0q\"1;1;8;6"),
        "{}",
        output.out
    );
    assert!(output.out.contains("[Image: shot.png]"));
}

#[test]
fn create_resolves_names_and_prints_the_issue() {
    let (server, cli) = connected();
    let output = cli.run(&[
        "issue",
        "create",
        "-p",
        "demo",
        "--subject",
        "S",
        "--description",
        "D",
        "--tracker",
        "bug",
        "--priority",
        "High",
        "--assignee",
        "John Doe",
        "--version",
        "v1.0",
        "--json",
    ]);
    assert_eq!(output.json()["id"], 99);
    assert_eq!(
        server.writes()[0].json(),
        json!({"issue": {
            "project_id": 5, "subject": "S", "description": "D", "tracker_id": 3,
            "priority_id": 4, "assigned_to_id": 7, "fixed_version_id": 21
        }})
    );
}

#[test]
fn create_asks_for_missing_values_on_a_terminal() {
    let (server, cli) = connected();
    assert_eq!(cli.run(&["issue", "create", "-p", "demo"]).code, 1);
    let output = cli.run_answering(&["issue", "create"], &["demo", "S", "", "@me"]);
    assert_eq!(output.code, 0, "{}", output.err);
    assert_eq!(
        server.writes()[0].json(),
        json!({"issue": {"project_id": 5, "subject": "S", "assigned_to_id": 7}})
    );
}

#[test]
fn close_handles_every_id_and_reports_failures() {
    let (server, cli) = connected();
    let output = cli.run(&["issue", "close", "1", "404", "3", "-m", "done", "--json"]);
    assert_eq!(output.code, 1);
    let result: Value = serde_json::from_str(&output.out).unwrap();
    assert_eq!(result["closed"].as_array().unwrap().len(), 2);
    assert_eq!(result["errors"][0]["id"], 404);
    // 完了済みの #3 は更新しない。
    let writes = server.writes();
    assert_eq!(writes.len(), 1);
    assert_eq!(
        writes[0].json(),
        json!({"issue": {"status_id": 5, "done_ratio": 100, "notes": "done"}})
    );
    // 擬似サーバーは状態を変えないため、変わっていないことを知らせる。
    assert!(output.err.contains("still 'New'"), "{}", output.err);
}

#[test]
fn a_key_echoed_by_the_server_is_redacted_from_partial_failures() {
    let server = Server::start(|request| match request.path() {
        "/issue_statuses.json" => handle(request),
        "/issues/1.json" if request.method == "GET" => handle(request),
        _ => status(422, json!({"errors": [format!("bad key {KEY}")]})),
    });
    let cli = Cli::connected(&server);
    let directory = cli.directory.path().join("files");
    for args in [
        &["issue", "close", "1", "--json"][..],
        &[
            "issue",
            "attachment",
            "download",
            "1",
            "--all",
            "-o",
            directory.to_str().unwrap(),
        ],
    ] {
        let output = cli.run(args);
        assert_eq!(output.code, 1);
        assert!(output.err.contains("[REDACTED]"), "{}", output.err);
        assert!(!output.err.contains(KEY), "{}", output.err);
        assert!(!output.out.contains(KEY), "{}", output.out);
    }
}

#[test]
fn downloads_stay_in_the_directory_and_do_not_overwrite() {
    let (server, cli) = connected();
    let directory = cli.directory.path().join("files");
    let path = directory.to_str().unwrap();
    for _ in 0..2 {
        let output = cli.run(&["issue", "attachment", "download", "1", "--all", "-o", path]);
        assert_eq!(output.code, 0, "{}", output.err);
    }
    let mut names: Vec<_> = fs::read_dir(&directory)
        .unwrap()
        .map(|entry| entry.unwrap().file_name().into_string().unwrap())
        .collect();
    names.sort();
    assert_eq!(names, ["a.txt", "a_1.txt", "shot.png", "shot_1.png"]);
    assert_eq!(fs::read(directory.join("a.txt")).unwrap(), b"hello");

    assert_eq!(
        cli.run(&["attachment", "download", "31", "-o", path]).code,
        1
    );
    fs::write(directory.join("a.txt"), "old").unwrap();
    let forced = cli.run(&["attachment", "download", "31", "-o", path, "--force"]);
    assert_eq!(forced.code, 0, "{}", forced.err);
    assert_eq!(fs::read(directory.join("a.txt")).unwrap(), b"hello");
    assert!(server.requests().iter().all(|r| r.key() == Some(KEY)));
}

#[test]
fn downloads_follow_another_origin_without_exposing_the_key() {
    let storage = Server::start(|_| bytes(200, b"hello".to_vec()));
    let encoded: String = KEY.bytes().map(|byte| format!("%{byte:02X}")).collect();
    let host = storage.origin.strip_prefix("http://").unwrap();
    for (location, followed) in [
        (format!("{}/signed/a.txt", storage.origin), true),
        (format!("{}/a.txt?key={KEY}", storage.origin), false),
        (format!("{}/a.txt?key={encoded}", storage.origin), false),
        (format!("http://user:password@{host}/a.txt"), false),
    ] {
        let before = storage.requests().len();
        let server = Server::start(move |request| match request.path() {
            "/attachments/download/31" => redirect(location.clone()),
            _ => handle(request),
        });
        let cli = Cli::connected(&server);
        let directory = cli.directory.path().join("files");
        let path = directory.to_str().unwrap();
        let output = cli.run(&["attachment", "download", "31", "-o", path]);

        let requests = storage.requests().split_off(before);
        if followed {
            assert_eq!(output.code, 0, "{}", output.err);
            assert_eq!(fs::read(directory.join("a.txt")).unwrap(), b"hello");
            assert_eq!(requests.len(), 1);
            assert_eq!(requests[0].key(), None);
        } else {
            assert_eq!(output.code, 1, "{}", output.out);
            assert!(requests.is_empty(), "{requests:?}");
            assert!(output.err.contains("redirected"), "{}", output.err);
            assert!(!output.err.contains(KEY), "{}", output.err);
            assert!(!output.err.contains(&encoded), "{}", output.err);
            assert_eq!(fs::read_dir(&directory).unwrap().count(), 0);
        }
    }
}

#[test]
fn json_keeps_a_null_due_date_and_does_not_invent_a_missing_one() {
    let server = Server::start(|_| {
        ok(json!({"issues": [
            {"id": 1, "due_date": "2026-01-31"},
            {"id": 2, "due_date": null},
            {"id": 3}
        ], "total_count": 3}))
    });
    let cli = Cli::connected(&server);
    let issues = cli.run(&["issue", "list", "--json"]).json();
    assert_eq!(issues[0]["due_date"], "2026-01-31");
    assert_eq!(issues[1].get("due_date"), Some(&Value::Null));
    assert_eq!(issues[2].get("due_date"), None);

    let table = cli.run(&["issue", "list"]);
    assert_eq!(table.out.matches("Not set").count(), 2, "{}", table.out);
}

#[test]
fn a_subpath_is_kept_for_every_kind_of_request() {
    let server = Server::start(|request| match request.method.as_str() {
        "PUT" => bytes(204, Vec::new()),
        _ if request.path().contains("download") => bytes(200, b"x".to_vec()),
        _ => ok(json!({
            "issues": [], "issue": {"id": 1},
            "attachment": {"id": 31, "filename": "a.txt"}
        })),
    });
    let mut cli = Cli::connected(&server);
    cli.env
        .insert("REDMINE_URL".into(), format!("{}/redmine/", server.origin));
    let path = cli.directory.path().to_str().unwrap().to_owned();
    for args in [
        vec!["issue", "list"],
        vec!["issue", "edit", "1", "--notes", "n"],
        vec!["attachment", "download", "31", "-o", &path],
    ] {
        let output = cli.run(&args);
        assert_eq!(output.code, 0, "{}", output.err);
    }
    let requests = server.requests();
    assert!(requests.len() >= 5);
    assert!(
        requests.iter().all(|r| r.path().starts_with("/redmine/")),
        "{requests:?}"
    );
}

#[test]
fn list_commands_support_json() {
    let (_server, cli) = connected();
    for (args, first_id) in [
        (vec!["user", "list"], 7),
        (vec!["project", "list"], 5),
        (vec!["status", "list"], 1),
        (vec!["priority", "list"], 4),
        (vec!["version", "list", "--project", "demo"], 21),
        (vec!["issue", "attachment", "list", "1"], 31),
    ] {
        let table = cli.run(&args);
        assert_eq!(table.code, 0, "{}", table.err);
        assert!(table.out.contains(&first_id.to_string()));
        let json = cli.run(&[&args[..], &["--json"]].concat()).json();
        assert_eq!(json[0]["id"], first_id, "{args:?}");
    }
}

#[test]
fn web_opens_the_url_with_translated_filters() {
    let (_server, mut cli) = connected();
    cli = cli.with_env("REDMINE_CLI_DISABLE_BROWSER", "1");
    let list = cli.run(&["issue", "list", "-a", "@me", "--web"]);
    assert!(
        list.out.contains("status_id=o&assigned_to_id=me"),
        "{}",
        list.out
    );
    let view = cli.run(&["issue", "view", "1", "--web"]);
    assert!(view.out.contains("/issues/1\n"), "{}", view.out);
}

#[test]
fn a_page_that_is_not_json_is_explained() {
    let server = Server::start(|_| bytes(200, b"<html>".to_vec()));
    let output = Cli::connected(&server).run(&["issue", "view", "1"]);
    assert_eq!(output.code, 1);
    assert!(
        output.err.contains("root of a Redmine server"),
        "{}",
        output.err
    );
}
