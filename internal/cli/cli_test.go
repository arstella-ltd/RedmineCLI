package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"image"
	"image/png"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"reflect"
	"runtime"
	"slices"
	"strings"
	"testing"
	"time"

	redminecli "github.com/arstella-ltd/RedmineCLI"
	"github.com/arstella-ltd/RedmineCLI/internal/auth"
)

const testKey = "0123456789abcdef-test-key"

// TestMain は、拡張機能として起動されたときに引数と環境変数を出力する。
func TestMain(m *testing.M) {
	if os.Getenv("EXTENSION_HELPER") == "1" {
		env := map[string]string{}
		for _, kv := range os.Environ() {
			if k, v, _ := strings.Cut(kv, "="); strings.HasPrefix(k, "REDMINE_") {
				env[k] = v
			}
		}
		json.NewEncoder(os.Stdout).Encode(map[string]any{"args": os.Args[1:], "env": env})
		os.Exit(3)
	}
	os.Exit(m.Run())
}

type memoryKeyring struct {
	items map[string]string
	err   error
}

func (k *memoryKeyring) Get(service, account string) (string, error) {
	if k.err != nil {
		return "", k.err
	}
	if v, ok := k.items[service+"/"+account]; ok {
		return v, nil
	}
	return "", auth.ErrNotFound
}

func (k *memoryKeyring) Set(service, account, secret string) error {
	if k.err == nil {
		k.items[service+"/"+account] = secret
	}
	return k.err
}

func (k *memoryKeyring) Delete(service, account string) error {
	delete(k.items, service+"/"+account)
	return k.err
}

type request struct {
	Method, Path string
	Query        url.Values
	Body         string
}

// harness は、サブパス /redmine で動く模擬の Redmine とコマンドの環境。
type harness struct {
	t        *testing.T
	base     string
	env      map[string]string
	ring     *memoryKeyring
	opened   []string
	requests []request
	// statusIgnored はステータスの変更をワークフローが拒む状態を再現する。
	statusIgnored bool
	issueStatus   map[string]int
	doneRatio     map[string]int
	// echo は、設定されていればすべての要求に応答する。
	echo http.HandlerFunc
	// updateError は、設定されていればチケットの更新を拒む応答の本文。
	updateError string
}

func newHarness(t *testing.T) *harness {
	t.Helper()
	h := &harness{
		t: t, env: map[string]string{"REDMINE_CONFIG_DIR": t.TempDir()},
		ring:        &memoryKeyring{items: map[string]string{}},
		issueStatus: map[string]int{"7": 1, "8": 1, "9": 6},
		doneRatio:   map[string]int{},
	}
	srv := httptest.NewServer(http.HandlerFunc(h.serve))
	t.Cleanup(srv.Close)
	h.base = srv.URL + "/redmine"
	return h
}

func (h *harness) serve(w http.ResponseWriter, r *http.Request) {
	body, _ := io.ReadAll(r.Body)
	path, ok := strings.CutPrefix(r.URL.Path, "/redmine/")
	if !ok {
		h.t.Errorf("the subpath is missing: %s", r.URL.Path)
	}
	if r.Header.Get("X-Redmine-API-Key") != testKey {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	h.requests = append(h.requests, request{r.Method, path, r.URL.Query(), string(body)})

	if h.echo != nil {
		h.echo(w, r)
		return
	}

	names := map[int]string{1: "New", 5: "Closed", 6: "Rejected"}
	issue := func(id string) map[string]any {
		status := h.issueStatus[id]
		return map[string]any{
			"id": json.Number(id), "subject": "件名 " + id, "description": "See ![shot](shot.png)\nend",
			"project": map[string]any{"id": 2, "name": "開発"}, "status": map[string]any{"id": status, "name": names[status]},
			"done_ratio": h.doneRatio[id], "created_on": "2026-01-01T00:00:00Z", "updated_on": "2026-01-02T00:00:00Z",
			"journals": []any{
				map[string]any{"id": 1, "user": map[string]any{"id": 5, "name": "Taro"}, "notes": "first comment", "created_on": "2026-01-01T01:00:00Z"},
				map[string]any{"id": 2, "user": map[string]any{"id": 5, "name": "Taro"}, "notes": "second comment", "created_on": "2026-01-01T02:00:00Z",
					"details": []any{map[string]any{"property": "attr", "name": "status_id", "old_value": "1", "new_value": "2"}}},
			},
			"attachments": []any{
				map[string]any{"id": 31, "filename": "shot.png", "filesize": 10, "content_type": "image/png", "content_url": "https://wrong-host.invalid/x", "created_on": "2026-01-01T00:00:00Z"},
				map[string]any{"id": 32, "filename": "../../evil.txt", "filesize": 7, "content_type": "text/plain", "content_url": "https://wrong-host.invalid/y", "created_on": "2026-01-01T00:00:00Z"},
			},
		}
	}
	reply := func(v any) { json.NewEncoder(w).Encode(v) }
	id := strings.TrimSuffix(strings.TrimPrefix(path, "issues/"), ".json")
	_, known := h.issueStatus[id]

	switch {
	case path == "users/current.json":
		reply(map[string]any{"user": map[string]any{"id": 5, "login": "taro", "firstname": "Taro", "lastname": "Yamada", "api_key": testKey}})
	case path == "users.json":
		reply(map[string]any{"total_count": 1, "users": []any{map[string]any{"id": 5, "login": "taro", "firstname": "Taro", "lastname": "Yamada", "mail": "taro@example.com"}}})
	case path == "projects.json":
		reply(map[string]any{"total_count": 2, "projects": []any{
			map[string]any{"id": 2, "identifier": "dev", "name": "開発", "is_public": true},
			map[string]any{"id": 3, "identifier": "ops", "name": "Ops", "is_public": false}}})
	case path == "projects/2/versions.json":
		reply(map[string]any{"versions": []any{map[string]any{"id": 11, "name": "v1.0", "status": "open"}}})
	case path == "issue_statuses.json":
		reply(map[string]any{"issue_statuses": []any{
			map[string]any{"id": 1, "name": "New", "is_closed": false},
			map[string]any{"id": 5, "name": "Closed", "is_closed": true},
			map[string]any{"id": 6, "name": "Rejected", "is_closed": true}}})
	case path == "enumerations/issue_priorities.json":
		reply(map[string]any{"issue_priorities": []any{map[string]any{"id": 4, "name": "高"}}})
	case path == "trackers.json":
		reply(map[string]any{"trackers": []any{map[string]any{"id": 1, "name": "Bug"}}})
	case path == "search.json":
		reply(map[string]any{"total_count": 3, "results": []any{
			map[string]any{"id": 7, "type": "issue"}, map[string]any{"id": 99, "type": "wiki-page"}, map[string]any{"id": 9, "type": "issue-closed"}}})
	case path == "issues.json" && r.Method == http.MethodPost:
		w.WriteHeader(http.StatusCreated)
		reply(map[string]any{"issue": issue("7")})
	case path == "issues.json":
		reply(map[string]any{"total_count": 1, "issues": []any{issue("7")}})
	case known && r.Method == http.MethodPut && h.updateError != "":
		w.WriteHeader(http.StatusUnprocessableEntity)
		io.WriteString(w, h.updateError)
	case known && r.Method == http.MethodPut:
		var in struct {
			Issue struct {
				StatusID  *int `json:"status_id"`
				DoneRatio *int `json:"done_ratio"`
			}
		}
		json.Unmarshal(body, &in)
		if in.Issue.StatusID != nil && !h.statusIgnored {
			h.issueStatus[id] = *in.Issue.StatusID
		}
		if in.Issue.DoneRatio != nil {
			h.doneRatio[id] = *in.Issue.DoneRatio
		}
		w.WriteHeader(http.StatusNoContent)
	case known:
		reply(map[string]any{"issue": issue(id)})
	case path == "attachments/31.json":
		reply(map[string]any{"attachment": issue("7")["attachments"].([]any)[0]})
	case path == "attachments/download/31":
		png.Encode(w, image.NewRGBA(image.Rect(0, 0, 4, 4)))
	case path == "attachments/download/32":
		io.WriteString(w, "content")
	default:
		w.WriteHeader(http.StatusNotFound)
	}
}

type result struct {
	code     int
	out, err string
}

func (h *harness) runWith(stdin string, change func(*App), args ...string) result {
	h.t.Helper()
	var out, errOut bytes.Buffer
	a := &App{
		In: strings.NewReader(stdin), Out: &out, Err: &errOut,
		Getenv:  func(k string) string { return h.env[k] },
		Environ: func() []string { return append(os.Environ(), "EXTENSION_HELPER=1") },
		Keyring: h.ring,
		Now:     func() time.Time { return time.Date(2026, 1, 3, 0, 0, 0, 0, time.UTC) },
		OpenURL: func(u string) error { h.opened = append(h.opened, u); return nil },
		ReadSecret: func() (string, error) {
			h.t.Error("a hidden prompt was shown")
			return "", io.EOF
		},
	}
	if change != nil {
		change(a)
	}
	code := a.Run(context.Background(), args)
	r := result{code, out.String(), errOut.String()}
	if strings.Contains(r.out+r.err, testKey) {
		h.t.Errorf("%v: the API key is shown", args)
	}
	return r
}

func (h *harness) run(args ...string) result {
	h.t.Helper()
	return h.runWith("", nil, args...)
}

// ok は成功を確かめ、標準出力を返す。
func (h *harness) ok(args ...string) string {
	h.t.Helper()
	r := h.run(args...)
	if r.code != 0 {
		h.t.Fatalf("%v: code = %d, stderr = %s", args, r.code, r.err)
	}
	return r.out
}

func (h *harness) fails(want string, args ...string) result {
	h.t.Helper()
	r := h.run(args...)
	if r.code != 1 || !strings.Contains(r.err, want) {
		h.t.Errorf("%v: code = %d, stderr = %q; want %q", args, r.code, r.err, want)
	}
	return r
}

func (h *harness) login(args ...string) {
	h.t.Helper()
	args = append([]string{"auth", "login", "--url", h.base + "/", "--with-token"}, args...)
	if r := h.runWith(testKey+"\n", nil, args...); r.code != 0 {
		h.t.Fatalf("login: %s", r.err)
	}
	h.requests = nil
}

func (h *harness) file(name string) string {
	data, _ := os.ReadFile(filepath.Join(h.env["REDMINE_CONFIG_DIR"], name))
	return string(data)
}

// sent は指定したメソッドで送った本文のうち、issue の内容を返す。
func (h *harness) sent(method string) []map[string]any {
	h.t.Helper()
	var bodies []map[string]any
	for _, r := range h.requests {
		if r.Method != method {
			continue
		}
		var body map[string]map[string]any
		if err := json.Unmarshal([]byte(r.Body), &body); err != nil {
			h.t.Fatalf("body = %q: %v", r.Body, err)
		}
		bodies = append(bodies, body["issue"])
	}
	return bodies
}

func TestLoginStoresKeyInKeyring(t *testing.T) {
	h := newHarness(t)
	h.login("--profile", "work")
	if got := h.ring.items["redmine-cli/"+h.base+"|work"]; got != testKey {
		t.Errorf("keyring = %v", h.ring.items)
	}
	cfg := h.file("config.yml")
	for _, want := range []string{"current_profile: work", "url: " + h.base + "\n", "auth_storage: keyring", "user_name: taro"} {
		if !strings.Contains(cfg, want) {
			t.Errorf("config.yml does not contain %q:\n%s", want, cfg)
		}
	}
	if strings.Contains(cfg, testKey) || h.file("credentials.yml") != "" {
		t.Error("the API key was written to a file")
	}
	if out := h.ok("auth", "status"); !strings.Contains(out, "Auth source: keyring") || !strings.Contains(out, "Connection:  OK") {
		t.Errorf("status = %s", out)
	}
}

func TestLoginWithInsecureStorageAndLogout(t *testing.T) {
	h := newHarness(t)
	h.login("--insecure-storage")
	if len(h.ring.items) != 0 || !strings.Contains(h.file("credentials.yml"), testKey) || strings.Contains(h.file("config.yml"), testKey) {
		t.Errorf("keyring = %v", h.ring.items)
	}
	if out := h.ok("auth", "status"); !strings.Contains(out, "Auth source: file") {
		t.Errorf("status = %s", out)
	}
	h.ok("auth", "logout")
	if h.file("credentials.yml") != "" {
		t.Error("credentials.yml remains")
	}
	h.fails("Run 'redmine auth login'", "issue", "list")
}

func TestLoginWithHiddenPrompt(t *testing.T) {
	h := newHarness(t)
	r := h.runWith(h.base+"\n", func(a *App) {
		a.Interactive = true
		a.ReadSecret = func() (string, error) { return testKey, nil }
	}, "auth", "login")
	if r.code != 0 || len(h.ring.items) != 1 {
		t.Errorf("result = %+v", r)
	}
}

func TestFailedLoginSavesNothing(t *testing.T) {
	h := newHarness(t)
	check := func(name string, r result) {
		if r.code != 1 || h.file("config.yml") != "" || h.file("credentials.yml") != "" || len(h.ring.items) != 0 {
			t.Errorf("%s: %+v", name, r)
		}
	}
	login := []string{"auth", "login", "--url", h.base, "--with-token"}
	check("wrong key", h.runWith("wrong", nil, login...))
	check("empty key", h.runWith("\n", nil, login...))
	check("no terminal", h.run("auth", "login", "--url", h.base))
	h.ring.err = errors.New("keyring is locked")
	r := h.runWith(testKey, nil, login...)
	check("locked keyring", r)
	if !strings.Contains(r.err, "--insecure-storage") {
		t.Errorf("stderr = %s", r.err)
	}
}

func TestLockedKeyringFailsWithoutFallback(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.ring.err = errors.New("keyring is locked")
	h.fails("keyring is locked", "issue", "list")
	h.env["REDMINE_API_KEY"] = testKey
	if out := h.ok("auth", "status"); !strings.Contains(out, "Auth source: env") {
		t.Errorf("status = %s", out)
	}
}

func TestEnvironmentOnlyUseWritesNothing(t *testing.T) {
	h := newHarness(t)
	h.env["REDMINE_API_KEY"], h.env["REDMINE_URL"] = testKey, h.base
	h.ok("issue", "list")
	if files, _ := os.ReadDir(h.env["REDMINE_CONFIG_DIR"]); len(files) != 0 {
		t.Errorf("files = %v", files)
	}
}

func TestIssueListSendsFilters(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.ok("issue", "ls", "-a", "@me", "--author", "Yamada Taro", "-p", "DEV", "--priority", "高", "--version", "v1.0",
		"-s", "all", "--sort", "updated_on:desc,id", "-L", "5", "--offset", "2")
	got := h.requests[len(h.requests)-1].Query
	want := url.Values{
		"assigned_to_id": {"me"}, "author_id": {"5"}, "project_id": {"2"}, "priority_id": {"4"}, "fixed_version_id": {"11"},
		"status_id": {"*"}, "sort": {"updated_on:desc,id"}, "limit": {"5"}, "offset": {"2"},
	}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("query = %v\nwant    %v", got, want)
	}
	h.ok("issue", "list")
	if q := h.requests[len(h.requests)-1].Query; q.Get("status_id") != "open" || q.Get("limit") != "30" {
		t.Errorf("default query = %v", q)
	}
	h.fails("--project is required", "issue", "list", "--version", "v1.0")
	h.fails(`project "none" not found. Available: dev, ops`, "issue", "list", "-p", "none")
	h.fails("invalid sort field", "issue", "list", "--sort", "bogus")
}

func TestIssueSearchAppliesFiltersToMatches(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.ok("issue", "list", "-q", "会議 & x", "-a", "5")
	if len(h.requests) != 2 || h.requests[0].Query.Get("q") != "会議 & x" {
		t.Fatalf("requests = %+v", h.requests)
	}
	q := h.requests[1].Query
	if q.Get("issue_id") != "7,9" || q.Get("assigned_to_id") != "5" || q.Get("status_id") != "*" {
		t.Errorf("query = %v", q)
	}
}

func TestJSONOutput(t *testing.T) {
	h := newHarness(t)
	h.login()
	narrow := func(a *App) { a.Width = 20 }
	for _, args := range [][]string{
		{"issue", "list", "--json"}, {"issue", "view", "7", "--json"}, {"issue", "attachment", "list", "7", "--json"},
		{"attachment", "view", "31", "--json"}, {"user", "list", "--json"}, {"project", "list", "--json"},
		{"status", "list", "--json"}, {"priority", "list", "--json"}, {"version", "list", "-p", "dev", "--json"},
		{"issue", "create", "-p", "dev", "--subject", "x", "--json"}, {"issue", "edit", "7", "--done-ratio", "0", "--json"},
	} {
		wide, small := h.run(args...), h.runWith("", narrow, args...)
		if wide.code != 0 || !json.Valid([]byte(wide.out)) || wide.out != small.out {
			t.Errorf("%v: code = %d, output = %s%s", args, wide.code, wide.out, wide.err)
		}
	}
	h.ok("config", "set", "defaultformat", "json")
	if out := h.ok("status", "list"); !json.Valid([]byte(out)) {
		t.Errorf("output_format is ignored: %s", out)
	}
}

func TestIssueEditSendsOnlyGivenFields(t *testing.T) {
	tests := []struct {
		args []string
		want map[string]any
	}{
		{[]string{"--done-ratio", "0"}, map[string]any{"done_ratio": 0.0}},
		{[]string{"--assignee", ""}, map[string]any{"assigned_to_id": ""}},
		{[]string{"--assignee=@me"}, map[string]any{"assigned_to_id": 5.0}},
		{[]string{"--version="}, map[string]any{"fixed_version_id": ""}},
		{[]string{"--version", "v1.0"}, map[string]any{"fixed_version_id": 11.0}},
		{[]string{"--description", ""}, map[string]any{"description": ""}},
		{[]string{"--status", "closed", "--priority", "高", "--notes", "done"}, map[string]any{"status_id": 5.0, "priority_id": 4.0, "notes": "done"}},
		{[]string{"--title", "new"}, map[string]any{"subject": "new"}},
	}
	for _, tt := range tests {
		h := newHarness(t)
		h.login()
		h.ok(append([]string{"issue", "edit", "7"}, tt.args...)...)
		if got := h.sent("PUT"); len(got) != 1 || !reflect.DeepEqual(got[0], tt.want) {
			t.Errorf("%v: sent %v, want %v", tt.args, got, tt.want)
		}
	}
	h := newHarness(t)
	h.login()
	h.fails("no changes specified", "issue", "edit", "7")
	h.fails("between 0 and 100", "issue", "edit", "7", "--done-ratio", "101")
	h.fails("issue #404 not found", "issue", "edit", "404", "--notes", "x")
	h.statusIgnored = true
	h.fails(`still "New"`, "issue", "edit", "7", "--status", "Closed")
}

func TestIssueCreate(t *testing.T) {
	h := newHarness(t)
	h.login()
	r := h.runWith("line 1\nline 2\n", nil, "issue", "create", "-p", "開発", "--subject", "新規", "-D", "-", "--tracker", "bug", "--priority", "4", "-a", "taro", "--version", "v1.0")
	want := map[string]any{
		"project_id": 2.0, "subject": "新規", "description": "line 1\nline 2\n", "tracker_id": 1.0,
		"priority_id": 4.0, "assigned_to_id": 5.0, "fixed_version_id": 11.0,
	}
	if got := h.sent("POST"); r.code != 0 || len(got) != 1 || !reflect.DeepEqual(got[0], want) {
		t.Errorf("sent %v, want %v (%s)", got, want, r.err)
	}
	if !strings.Contains(r.out, h.base+"/issues/7") {
		t.Errorf("output = %s", r.out)
	}
	h.fails("--project is required", "issue", "create", "--subject", "x")
	h.fails("--subject is required", "issue", "create", "-p", "dev")
	h.ok("config", "set", "default_project", "dev")
	h.ok("issue", "create", "--subject", "x")
}

func TestIssueComment(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.ok("issue", "comment", "7", "-m", "a \"quoted\" note")
	if got := h.sent("PUT"); len(got) != 1 || !reflect.DeepEqual(got[0], map[string]any{"notes": `a "quoted" note`}) {
		t.Errorf("sent %v", got)
	}
	h.fails("--message is required", "issue", "comment", "7")
}

func TestIssueCloseHandlesEachIssue(t *testing.T) {
	h := newHarness(t)
	h.login()
	r := h.fails("cannot close issue #404", "issue", "close", "404", "7", "9", "8", "-m", "done")
	if !strings.Contains(r.out, "Closed issue #7") || !strings.Contains(r.out, "Closed issue #8") || !strings.Contains(r.err, "#9 is already closed") {
		t.Errorf("result = %+v", r)
	}
	sent := h.sent("PUT")
	want := map[string]any{"status_id": 5.0, "done_ratio": 100.0, "notes": "done"}
	if len(sent) != 2 || !reflect.DeepEqual(sent[0], want) || h.issueStatus["9"] != 6 {
		t.Errorf("sent %v, statuses = %v", sent, h.issueStatus)
	}
	h.fails("not a closed status", "issue", "close", "7", "--status", "New")
}

func TestIssueCloseReportsIgnoredStatus(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.statusIgnored = true
	r := h.fails("workflow", "issue", "close", "7", "--json")
	var got struct {
		Closed []any
		Errors []struct {
			ID    int
			Error string
		}
	}
	if err := json.Unmarshal([]byte(r.out), &got); err != nil {
		t.Fatalf("output = %s: %v", r.out, err)
	}
	if got.Closed == nil || len(got.Closed) != 0 || len(got.Errors) != 1 || got.Errors[0].ID != 7 || !strings.Contains(got.Errors[0].Error, "workflow") {
		t.Errorf("output = %s", r.out)
	}
}

func TestIssueCloseJSON(t *testing.T) {
	h := newHarness(t)
	h.login()
	r := h.fails("cannot close issue #404", "issue", "close", "7", "9", "404", "--json")
	want := `{
  "closed": [
    {
      "id": 7,
      "subject": "件名 7",
      "status": "Closed",
      "done_ratio": 100
    },
    {
      "id": 9,
      "subject": "件名 9",
      "status": "Rejected",
      "done_ratio": 0
    }
  ],
  "errors": [
    {
      "id": 404,
      "error": "issue #404 not found"
    }
  ]
}
`
	if r.out != want {
		t.Errorf("output = %s\nwant %s", r.out, want)
	}
	if out := h.ok("issue", "close", "8", "--json"); !strings.Contains(out, `"errors": []`) {
		t.Errorf("output = %s", out)
	}
}

// 応答に API キーを含めるサーバーに対しても、キーを表示しない。
func TestEchoedAPIKeyIsNotShown(t *testing.T) {
	h := newHarness(t)
	h.login()
	encode := func(v any) string {
		data, _ := json.Marshal(v)
		return string(data)
	}
	for name, echo := range map[string]http.HandlerFunc{
		"JSON errors": func(w http.ResponseWriter, _ *http.Request) {
			w.WriteHeader(http.StatusUnprocessableEntity)
			io.WriteString(w, encode(map[string]any{"errors": []string{"bad key " + testKey}}))
		},
		"raw body": func(w http.ResponseWriter, _ *http.Request) {
			http.Error(w, "failed for "+testKey, http.StatusInternalServerError)
		},
		"redirect": func(w http.ResponseWriter, _ *http.Request) {
			w.Header().Set("Location", "https://other.example.com/?key="+testKey)
			w.WriteHeader(http.StatusFound)
		},
		"status name": func(w http.ResponseWriter, r *http.Request) {
			if !strings.HasSuffix(r.URL.Path, "/issue_statuses.json") {
				w.WriteHeader(http.StatusNotFound)
				return
			}
			io.WriteString(w, encode(map[string]any{"issue_statuses": []any{map[string]any{"id": 5, "name": testKey, "is_closed": true}}}))
		},
	} {
		h.echo = echo
		// runWith が、標準出力と標準エラーにキーがないことを確かめる。
		for _, args := range [][]string{
			{"auth", "status"}, {"issue", "list", "-q", testKey}, {"issue", "view", "7"}, {"issue", "close", "7", "--json"},
			{"issue", "close", "7", "--status", "x"}, {"issue", "comment", "7", "-m", "x"}, {"attachment", "download", "31", "-o", t.TempDir()},
		} {
			if r := h.run(append([]string{"--verbose"}, args...)...); r.code != 1 {
				t.Errorf("%s: %v: result = %+v", name, args, r)
			}
		}
		login := h.runWith(testKey, nil, "--verbose", "auth", "login", "--url", h.base, "--with-token")
		if login.code != 1 {
			t.Errorf("%s: login = %+v", name, login)
		}
	}

	// チケットごとのエラーは、標準エラーと JSON の両方に出る。
	h.echo = nil
	h.updateError = encode(map[string]any{"errors": []string{"bad key " + testKey}})
	r := h.fails("bad key [REDACTED]", "issue", "close", "7", "--json")
	if !strings.Contains(r.out, "bad key [REDACTED]") {
		t.Errorf("output = %s", r.out)
	}
}

func TestIssueView(t *testing.T) {
	h := newHarness(t)
	h.login()
	out := h.ok("issue", "view", "7")
	for _, want := range []string{"#7 件名 7", "開発", "second comment", "1 earlier comment(s)", "about 1 day ago", "shot.png"} {
		if !strings.Contains(out, want) {
			t.Errorf("output does not contain %q:\n%s", want, out)
		}
	}
	if strings.Contains(out, "first comment") || strings.Contains(out, "\x1bP") {
		t.Errorf("unexpected output:\n%s", out)
	}
	out = h.ok("issue", "view", "7", "--comments", "--image")
	if !strings.Contains(out, "first comment") || !strings.Contains(out, "Changed status_id from '1' to '2'") || !strings.Contains(out, "\x1bP") {
		t.Errorf("output with --comments --image:\n%q", out)
	}
	h.fails("invalid issue ID", "issue", "view", "abc")
	h.fails("issue #404 not found", "issue", "view", "404")
}

func TestWebDoesNotNeedAPIKeyForSingleIssue(t *testing.T) {
	h := newHarness(t)
	h.login()
	h.ok("issue", "list", "--web", "-p", "dev", "-s", "closed")
	h.ring.err = errors.New("locked")
	h.ok("issue", "view", "7", "--web")
	want := []string{h.base + "/issues?project_id=2&set_filter=1&status_id=c", h.base + "/issues/7"}
	if !slices.Equal(h.opened, want) {
		t.Errorf("opened %q, want %q", h.opened, want)
	}
}

func TestAttachmentDownload(t *testing.T) {
	h := newHarness(t)
	h.login()
	parent := t.TempDir()
	dir := filepath.Join(parent, "a", "b")
	h.ok("issue", "attachment", "download", "7", "-o", dir)
	h.ok("issue", "attachment", "download", "7", "-o", dir)
	var names []string
	entries, _ := os.ReadDir(dir)
	for _, e := range entries {
		names = append(names, e.Name())
	}
	if want := []string{"evil.txt", "evil_1.txt", "shot.png", "shot_1.png"}; !slices.Equal(names, want) {
		t.Errorf("files = %q, want %q", names, want)
	}
	if entries, _ := os.ReadDir(parent); len(entries) != 1 {
		t.Errorf("a file was written outside the output directory: %v", entries)
	}
	h.fails("already exists", "attachment", "download", "31", "-o", dir)
	h.ok("attachment", "download", "31", "-o", dir, "--force")
	if out := h.ok("attachment", "view", "31", "--image"); !strings.Contains(out, "\x1bP") {
		t.Errorf("no image in %q", out)
	}
}

func TestSafeFilename(t *testing.T) {
	for in, want := range map[string]string{
		`..\..\a.txt`: "a.txt", "/etc/passwd": "passwd", "..": "attachment", "": "attachment", "a:b?.txt": "ab.txt",
		"CON.txt": "_CON.txt", "資料.pdf": "資料.pdf", "name. ": "name",
	} {
		if got := safeFilename(in); got != want {
			t.Errorf("safeFilename(%q) = %q, want %q", in, got, want)
		}
	}
}

func TestListsAndPublicFilter(t *testing.T) {
	h := newHarness(t)
	h.login()
	if out := h.ok("user", "list"); strings.Contains(out, "taro@example.com") || !strings.Contains(out, "Taro Yamada") {
		t.Errorf("users = %s", out)
	}
	if out := h.ok("user", "list", "--all"); !strings.Contains(out, "taro@example.com") {
		t.Errorf("users = %s", out)
	}
	if out := h.ok("project", "list", "--public"); strings.Contains(out, "ops") || !strings.Contains(out, "dev") {
		t.Errorf("projects = %s", out)
	}
	h.fails("--project is required", "version", "list")
}

func TestConfig(t *testing.T) {
	h := newHarness(t)
	h.fails("Run 'redmine auth login' first", "config", "set", "default_project", "dev")
	h.login()
	h.login("--profile", "second")
	for _, kv := range [][2]string{{"time.format", "utc"}, {"page_size", "50"}, {"default-project", "dev"}, {"current_profile", "default"}} {
		h.ok("config", "set", kv[0], kv[1])
		if got := strings.TrimSpace(h.ok("config", "get", kv[0])); got != kv[1] {
			t.Errorf("%s = %q, want %q", kv[0], got, kv[1])
		}
	}
	if out := h.ok("config", "list"); !strings.Contains(out, "time_format") {
		t.Errorf("list = %s", out)
	}
	h.fails("unknown configuration key", "config", "set", "api_key", "x")
	h.fails("does not exist", "config", "set", "current_profile", "none")
	h.fails("1 to 100", "config", "set", "page_size", "0")
}

func TestVerboseShowsRequestsWithoutKey(t *testing.T) {
	h := newHarness(t)
	h.login()
	r := h.run("--verbose", "issue", "list", "--json")
	if !strings.Contains(r.err, "GET "+h.base+"/issues.json") || !json.Valid([]byte(r.out)) {
		t.Errorf("result = %+v", r)
	}
}

func TestExtension(t *testing.T) {
	h := newHarness(t)
	h.login("--profile", "work")
	h.ok("config", "set", "default_project", "dev")
	dir := t.TempDir()
	h.env["PATH"] = dir
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(exe)
	if err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"redmine-hello", "redmine-issue"} {
		if runtime.GOOS == "windows" {
			name += ".exe"
		}
		if err := os.WriteFile(filepath.Join(dir, name), data, 0o755); err != nil {
			t.Fatal(err)
		}
	}

	var out bytes.Buffer
	a := &App{
		In: strings.NewReader(""), Out: &out, Err: io.Discard, Keyring: h.ring,
		Getenv:  func(k string) string { return h.env[k] },
		Environ: func() []string { return append(os.Environ(), "EXTENSION_HELPER=1") },
	}
	args := []string{"a b", `"q"`, "--help", ""}
	if code := a.Run(context.Background(), append([]string{"hello"}, args...)); code != 3 {
		t.Errorf("exit code = %d, want 3", code)
	}
	var got struct {
		Args []string
		Env  map[string]string
	}
	if err := json.Unmarshal(out.Bytes(), &got); err != nil {
		t.Fatalf("output = %q: %v", out.String(), err)
	}
	want := map[string]string{
		"REDMINE_URL": h.base, "REDMINE_API_KEY": testKey, "REDMINE_USER": "taro", "REDMINE_PROJECT": "dev",
		"REDMINE_TIME_FORMAT": "relative", "REDMINE_OUTPUT_FORMAT": "table", "REDMINE_CONFIG_DIR": h.env["REDMINE_CONFIG_DIR"],
	}
	for k, v := range want {
		if got.Env[k] != v {
			t.Errorf("%s = %q, want %q", k, got.Env[k], v)
		}
	}
	if !slices.Equal(got.Args, args) {
		t.Errorf("args = %q, want %q", got.Args, args)
	}

	// 組み込みのコマンドを拡張機能で置き換えられない。
	if out := h.ok("issue", "list"); !strings.Contains(out, "SUBJECT") {
		t.Errorf("output = %s", out)
	}
	h.fails(`unknown command "missing"`, "missing")
}

func TestRootFlagsAndReference(t *testing.T) {
	h := newHarness(t)
	if out := h.ok("--version"); out != "0.9.3\n" {
		t.Errorf("version = %q", out)
	}
	if out := h.ok(); !strings.Contains(out, "Available Commands") {
		t.Errorf("help = %s", out)
	}
	if out := h.ok("--license"); !strings.Contains(out, "MIT License") || !strings.Contains(out, "spf13/cobra") {
		t.Errorf("license = %.300s", out)
	}
	out := h.ok("llms")
	for _, want := range []string{"redmine issue close <id>...", "--done-ratio", "redmine version list", "--license", "--verbose"} {
		if !strings.Contains(out, want) {
			t.Errorf("llms does not contain %q", want)
		}
	}
	h.fails("unknown flag", "issue", "list", "--bogus")
}

func TestThirdPartyNoticesListEveryModule(t *testing.T) {
	mod, err := os.ReadFile("../../go.mod")
	if err != nil {
		t.Fatal(err)
	}
	for _, line := range strings.Split(string(mod), "\n") {
		fields := strings.Fields(line)
		if !strings.HasPrefix(line, "\t") || len(fields) < 2 {
			continue
		}
		if want := fields[0] + " " + fields[1] + "\n"; !strings.Contains(redminecli.ThirdPartyNotices, want) {
			t.Errorf("THIRD-PARTY-NOTICES.txt does not contain %q", strings.TrimSpace(want))
		}
	}
}
