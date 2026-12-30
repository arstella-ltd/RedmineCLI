"""redmine の実行ファイルを、手元の模擬 Redmine サーバーに対して動かす E2E テスト。

使い方: uv run --no-project python tests/e2e.py [redmine.exe]
設定は一時フォルダーに置き、終わったら消す。グループごとに設定を分け、並列に走らせる。
"""
import concurrent.futures
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import traceback
import urllib.parse
import venv
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WINDOWS = os.name == "nt"
EXE = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else ROOT / ("redmine.exe" if WINDOWS else "redmine")
KEY = "e2e0123456789abcdef0123456789abcdef01234"
OTHER_KEY = "other6789abcdef0123456789abcdef01234567"
PREFIX = "/sub/redmine"  # サブパスを落とすと 404 になる


def png(width, height):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    row = b"\0" + bytes([200, 30, 30]) * width
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(row * height)) + chunk(b"IEND", b""))


FILES = {
    50: ("メモ 1.txt", "text/plain", "添付の本文\n".encode()),
    51: ("shot.png", "image/png", png(8, 7)),
    52: ("../../escape.txt", "text/plain", b"escaped"),
    54: ("moved.txt", "text/plain", b"moved"),  # 54 以降のダウンロードは転送される
    55: ("key.txt", "text/plain", b"key"),
    56: ("loop.txt", "text/plain", b"loop"),
    57: ("denied.txt", "text/plain", b"denied"),
    58: ("back.txt", "text/plain", b"back"),
    59: ("five.txt", "text/plain", b"five"),
    53: ("big.bin", "application/octet-stream", bytes(range(256)) * 40960),  # 10 MiB: pkg/http の既定の上限 8 MiB を超える
}
USERS = [{"id": i, "login": f"user{i}", "firstname": "Taro" if i == 7 else f"F{i}", "lastname": "山田" if i == 7 else f"L{i}",
          "mail": f"user{i}@example.test", "created_on": "2025-01-02T03:04:05Z"} for i in range(1, 131)]
STATUSES = [{"id": 1, "name": "New", "is_closed": False}, {"id": 2, "name": "In Progress", "is_closed": False}, {"id": 5, "name": "Closed", "is_closed": True}]
PRIORITIES = [{"id": 3, "name": "Low"}, {"id": 4, "name": "Normal"}]
PROJECTS = [{"id": 11, "name": "Web Site", "identifier": "web", "description": "d", "created_on": "2025-01-02T03:04:05Z"}]
VERSIONS = [{"id": 21, "name": "v1.0", "status": "open", "due_date": "2026-03-01"}]
TRACKERS = [{"id": 31, "name": "Bug"}]


def attachment(i):
    name, kind, data = FILES[i]
    # content_url は別のホストを指す。CLI がここへ API キーを送ってはならない。
    return {"id": i, "filename": name, "filesize": len(data), "content_type": kind, "description": "",
            "content_url": f"http://evil.invalid/{i}", "author": {"id": 7, "name": "山田 Taro"}, "created_on": "2025-05-01T00:00:00Z"}


class Redmine(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, key=KEY):
        super().__init__(("127.0.0.1", 0), Handler)
        self.key = key
        self.keys = set()  # 受け取った API キー
        self.log = []
        self.storage = ""  # 添付ファイルの転送先
        self.status = 302
        self.url = f"http://127.0.0.1:{self.server_port}{PREFIX}"
        self.issues = {}
        self.locked = 20
        self.unreadable = 21  # 更新した後は読めないチケット
        for i in range(1, 121):
            self.issues[i] = {
                "id": i, "subject": f"件名 {i} & \"quoted\" " + "x" * 90, "description": "line1\r\nline2 \x1b[31mred", "project": {"id": 11, "name": "Web Site"},
                "tracker": {"id": 31, "name": "Bug"}, "status": {"id": 1, "name": "New"}, "priority": {"id": 4, "name": "Normal"},
                "author": {"id": 7, "name": "山田 Taro"}, "assigned_to": {"id": 7, "name": "山田 Taro"}, "due_date": None,
                "done_ratio": 0, "created_on": "2025-05-01T00:00:00Z", "updated_on": "2025-05-02T00:00:00Z", "custom_fields": [{"id": 1, "value": "keep-me"}]}
        threading.Thread(target=self.serve_forever, daemon=True).start()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", kind="application/json", headers=()):
        data = body if isinstance(body, bytes) else json.dumps(body, ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(data)))
        for name, value in headers:
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(data)

    def handle_any(self):
        server = self.server
        body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        url = urllib.parse.urlsplit(self.path)
        q = dict(urllib.parse.parse_qsl(url.query, keep_blank_values=True))
        data = json.loads(body) if body else None
        server.log.append((self.command, url.path, q, data))
        key = self.headers.get("X-Redmine-API-Key")
        server.keys.add(key)
        if not url.path.startswith(PREFIX + "/"):
            return self.reply(404)
        path = url.path[len(PREFIX):]
        if path == "/moved/users/current.json":
            return self.reply(302, headers=[("Location", "https://elsewhere.test/")])
        # 受け取ったキーを、エラーの中へそのまま書き返すサーバー。
        if path.startswith("/echo-json/"):
            return self.reply(500, {"errors": [f"bad key {key}", f"{key[:9]}\x01{key[9:]}"]})
        if path.startswith("/echo-raw/"):
            return self.reply(500, f"<h1>bad key {key}</h1>".encode(), "text/html")
        if path.startswith("/echo-redirect/"):
            return self.reply(302, headers=[("Location", f"https://elsewhere.test/{key}/?key={key}")])
        # API キーの要らない保存先。受け取ったキーは server.keys に残る。
        if path == "/storage/moved":
            return self.reply(200, b"moved", "text/plain")
        if path == "/storage/denied":
            return self.reply(403)
        if path == "/storage/back":
            return self.reply(302, headers=[("Location", f"{server.storage}/back-home")])
        if path == "/issues/777.json":
            return self.reply(422, {"errors": [f"bad key {key}"]})
        if key != server.key:
            return self.reply(401)

        def page(name, items):
            offset, limit = int(q.get("offset", 0)), min(int(q.get("limit", 25)), 100)
            self.reply(200, {name: items[offset:offset + limit], "total_count": len(items), "offset": offset, "limit": limit})

        if path == "/users/current.json":
            return self.reply(200, {"user": {**USERS[6], "api_key": key}})
        if path == "/users.json":
            return page("users", USERS)
        if path == "/projects.json":
            return page("projects", PROJECTS)
        if path == "/projects/11/versions.json":
            return self.reply(200, {"versions": VERSIONS, "total_count": 1})
        if path == "/issue_statuses.json":
            return self.reply(200, {"issue_statuses": STATUSES})
        if path == "/enumerations/issue_priorities.json":
            return self.reply(200, {"issue_priorities": PRIORITIES})
        if path == "/trackers.json":
            return self.reply(200, {"trackers": TRACKERS})
        if path == "/search.json":
            return page("results", [{"id": 3, "title": "Bug #3", "type": "issue", "url": "", "description": "", "datetime": "2025-05-02T00:00:00Z"},
                                    {"id": 9, "title": "wiki", "type": "wiki-page", "url": "", "description": "", "datetime": "2025-05-02T00:00:00Z"}])
        if path == "/issues.json" and self.command == "GET":
            items = list(server.issues.values())
            if "issue_id" in q:
                items = [i for i in items if str(i["id"]) in q["issue_id"].split(",")]
            return page("issues", items)
        if path == "/issues.json" and self.command == "POST":
            if data["issue"].get("subject") == "reject":
                return self.reply(422, {"errors": ["Subject is invalid", "Second problem"]})
            return self.reply(201, {"issue": {**server.issues[1], "id": 900, "subject": data["issue"]["subject"]}})
        m = re.fullmatch(r"/issues/(\d+)\.json", path)
        if m:
            issue = server.issues.get(int(m[1]))
            if int(m[1]) == server.unreadable and self.command == "GET" and any(r[0] == "PUT" and r[1] == url.path for r in server.log):
                return self.reply(403)
            if not issue:
                return self.reply(404)
            if self.command == "PUT":
                change = data["issue"]
                if change.get("assigned_to_id") == "":
                    issue.pop("assigned_to", None)
                if "done_ratio" in change:
                    issue["done_ratio"] = change["done_ratio"]
                if "status_id" in change and issue["id"] != server.locked:  # ワークフローが許さない変更は、204 のまま無視される
                    issue["status"] = next({"id": s["id"], "name": s["name"]} for s in STATUSES if s["id"] == change["status_id"])
                return self.reply(204)
            extra = {}
            if "journals" in q.get("include", ""):
                extra["journals"] = [
                    {"id": 1, "user": {"id": 7, "name": "山田 Taro"}, "notes": "first note", "created_on": "2025-05-01T00:00:00Z", "details": []},
                    {"id": 2, "user": {"id": 7, "name": "山田 Taro"}, "notes": "second note", "created_on": "2025-05-02T00:00:00Z",
                     "details": [{"property": "attr", "name": "status_id", "old_value": "1", "new_value": "2"}]}]
            if "attachments" in q.get("include", ""):
                extra["attachments"] = [attachment(i) for i in (50, 51, 52)] if issue["id"] == 5 else []
            return self.reply(200, {"issue": {**issue, **extra}})
        m = re.fullmatch(r"/attachments/(\d+)\.json", path)
        if m and int(m[1]) in FILES:
            return self.reply(200, {"attachment": attachment(int(m[1]))})
        m = re.fullmatch(r"/attachments/download/(\d+)/.*", path)
        if m and 54 <= int(m[1]) <= 59:
            status, location = {
                54: (server.status, f"{server.storage}/moved?sig=a%20b"),
                55: (302, f"{server.storage}/moved?key=%{ord(key[0]):02x}{key[1:]}"),
                56: (302, "loop.txt"),
                57: (302, f"{server.storage}/denied"),
                58: (302, f"{server.storage}/back"),
                59: (302, f"five.txt?n={int(q.get('n', 0)) + 1}"),
            }[int(m[1])]
            if int(m[1]) == 59 and q.get("n") == "5":
                return self.reply(200, FILES[59][2], FILES[59][1])
            return self.reply(status, headers=[("Location", location)])
        if path == "/back-home":
            return self.reply(200, FILES[58][2], FILES[58][1])
        if m and int(m[1]) in FILES:
            return self.reply(200, FILES[int(m[1])][2], FILES[int(m[1])][1])
        self.reply(404)

    do_GET = do_POST = do_PUT = handle_any


class Cli:
    """1 グループ分の設定フォルダーとサーバー。全出力を残し、最後にキーの混入を調べる。"""

    def __init__(self, base, name):
        self.dir = Path(base) / name
        self.dir.mkdir()
        self.server = Redmine()
        self.output = []
        self.env = {k: v for k, v in os.environ.items() if not k.upper().startswith("REDMINE_")}
        self.env.update(REDMINE_CONFIG_DIR=str(self.dir / "config"), REDMINE_CLI_DISABLE_BROWSER="1", LOCALAPPDATA=str(self.dir / "local"))

    def __call__(self, *args, code=0, stdin="", env=None):
        r = subprocess.run([str(EXE), *args], input=stdin.encode(), capture_output=True, env={**self.env, **(env or {})}, cwd=self.dir, timeout=60)
        out, err = r.stdout.decode(), r.stderr.decode()
        self.output.append(out + err)
        assert r.returncode == code, f"{args}: exit {r.returncode}, expected {code}\n{out}\n{err}"
        self.err = err
        return out

    def login(self, *extra):
        return self("auth", "login", "--url", self.server.url + "/", "--with-token", *(extra or ("--insecure-storage",)), stdin=KEY + "\n")

    def last(self, method):
        return [r for r in self.server.log if r[0] == method][-1]


def has(text, *parts):
    for p in parts:
        assert p in text, f"{p!r} is missing in:\n{text}"


def test_auth_file(cli):
    has(cli("auth", "status", code=1) + cli.err, "redmine auth login")
    cli("auth", "login", "--url", cli.server.url, "--with-token", "--insecure-storage", stdin="wrong-key", code=1)
    has(cli.err, "Authentication failed")
    assert not (cli.dir / "config").exists(), "a failed login must not save anything"
    has(cli.login(), "山田", "credentials.yml")
    config = (cli.dir / "config/config.yml").read_text("utf-8")
    has(config, cli.server.url, "file", "user7")
    assert KEY not in config
    has((cli.dir / "config/credentials.yml").read_text("utf-8"), KEY)
    if WINDOWS:
        acl = subprocess.run(["icacls", str(cli.dir / "config/credentials.yml")], capture_output=True, text=True, errors="replace").stdout
        entries = re.findall(r":\(.*?\)", acl)
        assert entries == [":(F)"], f"only the current user may have access:\n{acl}"
    else:
        assert (cli.dir / "config/credentials.yml").stat().st_mode & 0o777 == 0o600
    has(cli("auth", "status"), "default", cli.server.url, "file (credentials.yml", "OK")
    has(cli("auth", "status", env={"REDMINE_API_KEY": KEY}), "env (REDMINE_API_KEY)")
    has(cli("auth", "status", env={"REDMINE_API_KEY": "bad"}, code=1) + cli.err, "Authentication failed")
    has(cli("auth", "logout"), "Removed")
    assert not (cli.dir / "config/credentials.yml").exists()
    cli("issue", "list", code=1)
    has(cli.err, "No API key is stored")
    cli("auth", "login", "--url", cli.server.url + "/moved", "--with-token", "--insecure-storage", stdin=KEY, code=1)
    has(cli.err, "redirected to https://elsewhere.test/")
    cli("auth", "login", "--url", "http://127.0.0.1:1", "--with-token", "--insecure-storage", stdin=KEY, code=1)
    has(cli.err, "Cannot connect")
    cli("auth", "login", "--url", cli.server.url, stdin=KEY, code=1)
    has(cli.err, "--with-token")


def test_key_redaction(cli):
    for path, message in [("echo-json", "bad key [REDACTED]; [REDACTED]"), ("echo-raw", "HTTP 500"), ("echo-redirect", "https://elsewhere.test/[REDACTED]/?key=[REDACTED]")]:
        url = f"{cli.server.url}/{path}"
        cli("auth", "login", "--url", url, "--with-token", "--insecure-storage", "--verbose", stdin=KEY, code=1)
        has(cli.err, message)
        cli("issue", "list", "--verbose", env={"REDMINE_URL": url, "REDMINE_API_KEY": KEY}, code=1)
        has(cli.err, message)
    cli.login()
    cli("issue", "view", "777", code=1)
    has(cli.err, "bad key [REDACTED]")
    has(cli("issue", "close", "777", "--json", code=1), "bad key [REDACTED]")
    cli("issue", "list", "--search", KEY, "--verbose")
    has(cli.err, "q=[REDACTED]")


def test_key_is_bound_to_url(cli):
    other = Redmine(OTHER_KEY)
    login = ("auth", "login", "--url", other.url, "--with-token", "--insecure-storage")
    config, credentials = cli.dir / "config/config.yml", cli.dir / "config/credentials.yml"
    try:
        cli.login()
        saved = config.read_text("utf-8")
        if WINDOWS:
            # 開いたままのファイルは置き換えられない。config.yml の保存だけを失敗させる。
            with config.open():
                cli(*login, stdin=OTHER_KEY, code=1)
            has(cli.err, "config.yml")
            assert config.read_text("utf-8") == saved
            assert OTHER_KEY not in credentials.read_text("utf-8"), "the orphaned key must be rolled back"
            has(cli("auth", "status"), cli.server.url, "OK")
            assert cli.server.keys == {KEY}, "the new key reached the old server"
        # config.yml の URL だけが変わったら、保存済みのキーを使わない。
        other.keys.clear()
        config.write_text(saved.replace(cli.server.url, other.url), "utf-8")
        cli("issue", "list", code=1)
        has(cli.err, "No API key is stored")
        assert not other.log[1 if WINDOWS else 0:], "the saved key was sent to another server"
        config.write_text(saved, "utf-8")
        cli(*login, stdin=OTHER_KEY)
        text = credentials.read_text("utf-8")
        assert OTHER_KEY in text and KEY not in text, "the previous key must be removed"
        has(cli("auth", "status"), other.url, "OK")
        assert OTHER_KEY not in "".join(cli.output)
    finally:
        other.shutdown()
        other.server_close()


def test_url_override(cli):
    other = Redmine(OTHER_KEY)
    both = {"REDMINE_URL": other.url + "/", "REDMINE_API_KEY": OTHER_KEY}
    try:
        # プロファイルが無くても、2 つの環境変数だけで動く。
        has(cli("auth", "status", env=both), other.url, "env (REDMINE_API_KEY)", "OK")
        assert not (cli.dir / "config").exists()
        cli.login()
        has(cli("auth", "status", env=both), other.url)
        assert cli.server.keys == {KEY}
        count = len(other.log)
        has(cli("auth", "status", env={"REDMINE_URL": other.url}), cli.server.url, "OK")
        assert len(other.log) == count and other.keys == {OTHER_KEY}, "the saved key was sent to REDMINE_URL"
        cli("issue", "list", env={**both, "REDMINE_URL": "nope"}, code=1)
        has(cli.err, "REDMINE_URL: Invalid URL")
        assert OTHER_KEY not in "".join(cli.output)
    finally:
        other.shutdown()
        other.server_close()


def test_auth_keyring(cli):
    if not WINDOWS:
        return
    profile = f"e2e-{os.getpid()}"
    target = f"redmine-cli:{cli.server.url}|{profile}"
    try:
        has(cli.login("--profile", profile), "OS keyring")
        has(subprocess.run(["cmdkey", f"/list:{target}"], capture_output=True, text=True, errors="replace").stdout, target)
        assert not (cli.dir / "config/credentials.yml").exists()
        has(cli("auth", "status"), "keyring", "OK")
        has(cli("issue", "list", "--limit", "1"), "#1")
        # 保存先をファイルへ変えると、キーリングのほうは消える。
        cli.login("--profile", profile, "--insecure-storage")
        assert target not in subprocess.run(["cmdkey", f"/list:{target}"], capture_output=True, text=True, errors="replace").stdout.split("\n", 2)[-1]
        cli.login("--profile", profile)
        assert not (cli.dir / "config/credentials.yml").exists()
        has(cli("auth", "logout", "--profile", profile), "Removed")
        has(cli("auth", "logout", "--profile", profile), "No API key was stored")
        cli("auth", "status", code=1)
        has(cli.err, "No API key is stored")
    finally:
        subprocess.run(["cmdkey", f"/delete:{target}"], capture_output=True)


def test_issue_read(cli):
    cli.login()
    out = cli("issue", "list")
    has(out, "ID", "SUBJECT", "#1", "#30", "New", "山田 Taro", "Not set")
    assert "#31 " not in out
    issues = json.loads(cli("issue", "ls", "--limit", "110", "--offset", "5", "--json"))
    assert [i["id"] for i in issues] == list(range(6, 116)), "pages of 100 are joined"
    assert issues[0]["custom_fields"][0]["value"] == "keep-me"
    raw = cli("issue", "list", "--limit", "1", "--json")
    assert max(map(len, raw.splitlines())) > 100, "long strings are not wrapped"
    cli("issue", "list", "--assignee", "@me", "--status", "in progress", "--project", "web", "--priority", "low", "--author", "山田 taro",
        "--version", "v1.0", "--sort", "priority:desc,id")
    q = cli.last("GET")[2]
    want = {"assigned_to_id": "7", "status_id": "2", "project_id": "11", "priority_id": "3", "author_id": "7", "fixed_version_id": "21", "sort": "priority:desc,id"}
    assert want.items() <= q.items(), q
    cli("issue", "list", "-s", "all")
    assert cli.last("GET")[2]["status_id"] == "*"
    found = json.loads(cli("issue", "list", "--search", "a b&c", "--assignee", "7", "--json"))
    assert [i["id"] for i in found] == [3]
    assert any(r[1].endswith("/search.json") and r[2]["q"] == "a b&c" for r in cli.server.log)
    assert cli.last("GET")[2]["assigned_to_id"] == "7"
    has(cli("issue", "list", "--web", "-a", "@me", "-s", "open"), f"{cli.server.url}/issues?set_filter=1&assigned_to_id=7&status_id=o")
    for bad, message in [(["--status", "nope"], "Status 'nope' not found."), (["--sort", "x"], "Invalid sort"), (["--limit", "x"], "expected a number"),
                         (["--version", "v1.0"], "--project"), (["--bogus"], "Unknown option"), (["-a", "ghost"], "User 'ghost' not found.")]:
        cli("issue", "list", *bad, code=1)
        has(cli.err, message)

    view = cli("issue", "view", "5")
    has(view, "#5 件名 5", "line2 [31mred", "second note", "Not showing 1 comments", "メモ 1.txt", "Changed status_id from '1' to '2'")
    assert "\x1b" not in view and "first note" not in view
    has(cli("issue", "view", "5", "--comments"), "first note", "second note")
    has(cli("issue", "view", "5", "--absolute-time"), "2025-05-0")
    assert len(json.loads(cli("issue", "view", "5", "--json"))["journals"]) == 2
    has(cli("issue", "view", "5", "--web"), f"{cli.server.url}/issues/5")
    has(cli("issue", "view", "5", "--image"), "\x1bP0;1;0q\"1;1;8;7", "\x1b\\", "[Image: shot.png]")
    cli("issue", "view", "999", code=1)
    has(cli.err, "Issue #999 not found.")
    cli("issue", "view", "abc", code=1)
    cli("issue", "view", "5", "--verbose")
    has(cli.err, "> ", "/issues/5.json", "< 200")


def test_issue_write(cli):
    cli.login()
    has(cli("issue", "create", "--project", "web", "--subject", "新規 \"q\"", "--description", "a\nb", "--tracker", "bug", "--priority", "Low",
            "--assignee", "@me", "--version", "v1.0"), "✓ Issue #900 created: 新規 \"q\"", f"{cli.server.url}/issues/900")
    assert cli.last("POST")[3]["issue"] == {"project_id": 11, "subject": "新規 \"q\"", "description": "a\nb", "tracker_id": 31, "priority_id": 3,
                                            "assigned_to_id": 7, "fixed_version_id": 21}
    assert json.loads(cli("issue", "create", "-p", "11", "-t", "x", "--json"))["id"] == 900
    cli("issue", "create", "-p", "11", "-t", "reject", code=1)
    has(cli.err, "Subject is invalid; Second problem")
    cli("issue", "create", "-t", "x", code=1)
    has(cli.err, "--project is required")
    cli("config", "set", "default_project", "web")
    cli("issue", "create", "-t", "x")

    def edited(*args):
        cli("issue", "edit", "8", *args)
        return cli.last("PUT")[3]["issue"]

    # 3 通り: 触らない、消す、入れる。
    assert edited("--subject", "s") == {"subject": "s"}
    assert edited("--assignee", "") == {"assigned_to_id": ""}
    assert edited("--assignee=user9") == {"assigned_to_id": 9}
    assert edited("--description", "", "--done-ratio", "40", "--version", "v1.0", "--notes", "n", "--status", "2", "--priority", "Normal") == {
        "description": "", "done_ratio": 40, "fixed_version_id": 21, "notes": "n", "status_id": 2, "priority_id": 4}
    assert edited("--version", "") == {"fixed_version_id": ""}
    assert "assigned_to" not in json.loads(cli("issue", "edit", "8", "--assignee", "", "--json"))
    puts = sum(r[0] == "PUT" for r in cli.server.log)
    for bad, message in [([], "At least one option"), (["--status", "closed"], "Cannot directly set status"), (["--done-ratio", "101"], "between 0 and 100"), (["--subject", ""], "cannot be empty")]:
        # "closed" は一覧に同名の状態があっても、状態の種類を指す語として拒む。
        cli("issue", "edit", "8", *bad, code=1)
        has(cli.err, message)
    assert puts == sum(r[0] == "PUT" for r in cli.server.log), "rejected edits must not reach the server"

    has(cli("issue", "comment", "8", "-m", "コメント"), "✓ Comment added to issue #8")
    assert cli.last("PUT")[3]["issue"] == {"notes": "コメント"}
    cli("issue", "comment", "999", "-m", "x", code=1)
    cli("issue", "comment", "8", code=1)

    has(cli("issue", "close", "10", "11", "-m", "done"), "✓ Issue #10 closed", "✓ Issue #11 closed")
    assert cli.last("PUT")[3]["issue"] == {"status_id": 5, "done_ratio": 100, "notes": "done"}
    cli("issue", "close", "10")
    has(cli.err, "already closed")
    result = json.loads(cli("issue", "close", "999", "12", "--json", code=1))
    assert [c["id"] for c in result["closed"]] == [12] and [e["id"] for e in result["errors"]] == [999]
    # 終了済みのチケットも、変更せずに現在の値で closed に入れる。
    cli.server.issues[13].update(status={"id": 5, "name": "Closed"}, done_ratio=30)
    puts = sum(r[0] == "PUT" for r in cli.server.log)
    result = json.loads(cli("issue", "close", "13", "--json"))
    subject = cli.server.issues[13]["subject"]
    assert result == {"closed": [{"id": 13, "subject": subject, "status": "Closed", "done_ratio": 30}], "errors": []}, result
    has(cli.err, "already closed")
    assert puts == sum(r[0] == "PUT" for r in cli.server.log), "a closed issue must not be changed"
    # 成功応答のまま無視された変更は、読み直して失敗にする。
    result = json.loads(cli("issue", "close", "20", "14", "--json", code=1))
    assert [(c["id"], c["status"], c["done_ratio"]) for c in result["closed"]] == [(14, "Closed", 100)], result
    assert [e["id"] for e in result["errors"]] == [20]
    has(result["errors"][0]["error"], "The status is still 'New'", "workflow")
    assert "closed:" not in cli("issue", "close", "20", code=1)
    has(cli.err, "Issue #20: The status is still 'New'")
    cli("issue", "close", "21", code=1)
    has(cli.err, "The update was sent, but the result cannot be read")


def test_attachments(cli):
    cli.login()
    has(cli("issue", "attachment", "list", "5"), "#50", "メモ 1.txt", "image/png")
    assert [a["id"] for a in json.loads(cli("issue", "attachment", "list", "5", "--json"))] == [50, 51, 52]
    has(cli("issue", "attachment", "list", "6"), "No attachments")
    assert json.loads(cli("issue", "attachment", "list", "6", "--json")) == []
    for _ in range(2):
        cli("issue", "attachment", "download", "5", "-o", "files")
    names = sorted(p.name for p in (cli.dir / "files").iterdir())
    assert names == sorted(["メモ 1.txt", "メモ 1_1.txt", "shot.png", "shot_1.png", "escape.txt", "escape_1.txt"]), names
    assert (cli.dir / "files/shot.png").read_bytes() == FILES[51][2]
    has(cli("attachment", "view", "50"), "メモ 1.txt", "text/plain")
    assert json.loads(cli("attachment", "view", "50", "--json"))["id"] == 50
    has(cli("attachment", "download", "53"), "big.bin")
    assert (cli.dir / "big.bin").read_bytes() == FILES[53][2]
    cli("attachment", "download", "53", code=1)
    has(cli.err, "--force")
    cli("attachment", "download", "53", "--force")
    cli("attachment", "view", "999", code=1)
    has(cli.err, "Attachment #999 not found.")


def test_attachment_redirects(cli):
    storage = Redmine(OTHER_KEY)  # ポートが違うので別のオリジン
    try:
        cli.login()
        cli.server.storage = f"{storage.url}/storage"
        for status in (301, 302, 303, 307, 308):
            cli.server.status = status
            cli("attachment", "download", "54", "--force", "--verbose")
            has(cli.err, f"< {status} ", f" {storage.url}/storage/moved?sig=a%20b")
            assert (cli.dir / "moved.txt").read_bytes() == b"moved"
            (cli.dir / "moved.txt").unlink()
        assert len(storage.log) == 5 and storage.log[0][2] == {"sig": "a b"}
        assert storage.keys == {None}, "the API key was sent to another origin"

        storage.log.clear()
        cli("attachment", "download", "55", code=1)
        has(cli.err, "contains the API key")
        assert KEY[1:] not in cli.err
        assert not storage.log, "a URL with the API key must not be requested"
        cli("attachment", "download", "57", code=1)
        has(cli.err, f"The download from {storage.url[:-len(PREFIX)]} failed with HTTP 403")

        # 同じオリジンの中の転送と、別のオリジンから戻る転送にはキーを付ける。
        cli("attachment", "download", "59")
        assert (cli.dir / "five.txt").read_bytes() == b"five"
        before = len(cli.server.log)
        cli("attachment", "download", "56", code=1)
        has(cli.err, "redirected more than 5 times")
        assert len(cli.server.log) - before == 7, "one lookup, one download, and five redirects"
        storage.storage = cli.server.url
        cli("attachment", "download", "58")
        assert (cli.dir / "back.txt").read_bytes() == b"back"
        assert cli.server.keys == {KEY} and storage.keys == {None}
        for name in ("key.txt", "loop.txt", "denied.txt"):
            assert not (cli.dir / name).exists(), f"{name} must not be saved"
    finally:
        storage.shutdown()
        storage.server_close()


def test_lists_and_config(cli):
    cli.login()
    has(cli("user", "list", "--limit", "7", "--all"), "LOGIN", "user7@example.test", "Taro 山田")
    assert len(json.loads(cli("user", "list", "--limit", "125", "--json"))) == 125
    for name, header, count in [("project", "IDENTIFIER", 1), ("status", "CLOSED", 3), ("priority", "Normal", 2)]:
        has(cli(name, "list"), header)
        assert len(json.loads(cli(name, "list", "--json"))) == count
    has(cli("version", "list", "--project", "web"), "v1.0", "2026-03-01")
    assert json.loads(cli("version", "list", "-p", "11", "--json"))[0]["id"] == 21
    cli("version", "list", code=1)

    cli("config", "set", "time_format", "utc")
    assert cli("config", "get", "time.format") == "utc\n"
    has(cli("project", "list"), "2025-01-02 03:04:05 UTC")
    cli("config", "set", "page_size", "2")
    has(cli("config", "list"), "page_size=2", "time_format=utc", "current_profile=default")
    assert "#3 " not in cli("issue", "list")
    cli("config", "set", "output_format", "json")
    json.loads(cli("status", "list"))
    for args in [("nope", "1"), ("page_size", "0"), ("time_format", "x"), ("current_profile", "ghost")]:
        cli("config", "set", *args, code=1)
    # ログインし直しても設定は残る。
    cli.login()
    assert cli("config", "get", "page_size") == "2\n"


def test_root(cli):
    has(cli(), "Usage:")
    has(cli("--help"), "issue list", "--license")
    has(cli("issue", "--help"), "issue close")
    has(cli("issue", "list", "--help"), "--assignee")
    version = re.search(r'version: "([^"]+)"', (ROOT / "package.blood").read_text("utf-8"))[1]
    assert cli("--version") == f"redmine {version}\n"
    has(cli("--license"), "MIT")
    has(cli("llms"), "# RedmineCLI", "redmine issue edit <id>", "--insecure-storage", "REDMINE_API_KEY")
    cli("no-such-command", code=1)
    has(cli.err, "redmine-no-such-command")
    cli("issue", "nope", code=1)


def test_extension(cli):
    cli.login()
    home = cli.dir / "local/redmine/extensions"
    if WINDOWS:
        # venv の python.exe を、そのまま拡張の実行ファイルとして使う。
        venv.create(cli.dir / "venv", with_pip=False)
        home.mkdir(parents=True)
        shutil.copy(cli.dir / "venv/Scripts/python.exe", home / "redmine-echo.exe")
        shutil.copy(cli.dir / "venv/pyvenv.cfg", home / "pyvenv.cfg")
    else:
        cli.env["HOME"] = str(cli.dir)
        home = cli.dir / ".local/share/redmine/extensions"
        home.mkdir(parents=True)
        (home / "redmine-echo").symlink_to(sys.executable)
    script = cli.dir / "echo.py"
    script.write_text("import json, os, sys\nenv = {k: v for k, v in os.environ.items() if k.startswith('REDMINE_')}\n"
                      "env['key_ok'] = env.pop('REDMINE_API_KEY', '') == sys.argv[1][::-1]\n"
                      "print(json.dumps([env, sys.argv[2:], sys.stdin.read()]))\nsys.exit(7)\n")
    tricky = ["a b", "", 'q"uote', "back\\", "--json", "%PATH%", "日本 & x"]
    env, args, stdin = json.loads(cli("echo", str(script), KEY[::-1], *tricky, code=7, stdin="piped"))
    assert args == tricky, args
    assert stdin == "piped"
    assert env["key_ok"] is True
    assert env["REDMINE_URL"] == cli.server.url and env["REDMINE_USER"] == "user7" and env["REDMINE_TIME_FORMAT"] == "relative"
    assert env["REDMINE_OUTPUT_FORMAT"] == "table" and env["REDMINE_CONFIG_DIR"] == str(cli.dir / "config")
    both = {"REDMINE_URL": cli.server.url + "/other", "REDMINE_API_KEY": KEY}
    env = json.loads(cli("echo", str(script), KEY[::-1], code=7, env=both))[0]
    assert env["key_ok"] is True and env["REDMINE_URL"] == both["REDMINE_URL"] and env["REDMINE_USER"] == ""
    env = json.loads(cli("echo", str(script), KEY[::-1], code=7, env={"REDMINE_URL": both["REDMINE_URL"]}))[0]
    assert env["key_ok"] is True and env["REDMINE_URL"] == cli.server.url
    if WINDOWS:
        (home / "redmine-batch.cmd").write_text("@echo hi\n")
        cli("batch", code=1)
        has(cli.err, "batch file")


def run(base, test):
    cli = Cli(base, test.__name__)
    started = time.monotonic()
    try:
        test(cli)
        # ログ、詳細表示、エラーのどこにもキーが出ていないこと。
        assert KEY not in "".join(cli.output), "the API key was printed"
        return test.__name__, None, time.monotonic() - started
    except Exception:
        return test.__name__, traceback.format_exc(), time.monotonic() - started
    finally:
        cli.server.shutdown()
        cli.server.server_close()


def main():
    tests = [f for name, f in globals().items() if name.startswith("test_")]
    with tempfile.TemporaryDirectory(prefix="redmine-e2e-") as base, concurrent.futures.ThreadPoolExecutor(4) as pool:
        results = list(pool.map(lambda t: run(base, t), tests))
    for name, error, seconds in results:
        print(f"{'FAIL' if error else 'ok  '} {name} ({seconds:.1f} s)")
        if error:
            print(error)
    failed = sum(1 for r in results if r[1])
    print(f"{len(results) - failed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
