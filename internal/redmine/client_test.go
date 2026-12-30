package redmine

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"
)

func ptr[T any](v T) *T { return &v }

func TestIssueInputDistinguishesUnsetZeroAndClear(t *testing.T) {
	tests := []struct {
		name string
		in   IssueInput
		want string
	}{
		{"unset", IssueInput{}, `{}`},
		{"zero and empty values", IssueInput{DoneRatio: ptr(0), Description: ptr("")}, `{"description":"","done_ratio":0}`},
		{"clear references", IssueInput{AssignedToID: ClearRef(), FixedVersionID: ClearRef()}, `{"assigned_to_id":"","fixed_version_id":""}`},
		{"set references", IssueInput{AssignedToID: RefTo(5)}, `{"assigned_to_id":5}`},
	}
	for _, tt := range tests {
		got, err := json.Marshal(tt.in)
		if err != nil || string(got) != tt.want {
			t.Errorf("%s: %s, %v; want %s", tt.name, got, err, tt.want)
		}
	}
}

func TestPagesAreReadUntilLimitOrTotal(t *testing.T) {
	const total = 230
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		var limit, offset int
		fmt.Sscan(r.FormValue("limit"), &limit)
		fmt.Sscan(r.FormValue("offset"), &offset)
		if limit > 100 {
			t.Errorf("limit = %d", limit)
		}
		users := []User{}
		for id := offset + 1; id <= min(total, offset+limit); id++ {
			users = append(users, User{ID: id})
		}
		json.NewEncoder(w).Encode(map[string]any{"users": users, "total_count": total})
	}))
	defer srv.Close()
	c := New(srv.URL, "k", nil)
	for limit, want := range map[int]int{0: total, 30: 30, 150: 150, 500: total} {
		users, err := c.Users(context.Background(), limit)
		if err != nil || len(users) != want {
			t.Errorf("limit %d: %d users, %v; want %d", limit, len(users), err, want)
		}
	}
}

func TestUpdateFailsOnRedirect(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/new" {
			t.Error("the redirect was followed")
		}
		http.Redirect(w, r, "/new", http.StatusFound)
	}))
	defer srv.Close()
	err := New(srv.URL, "k", nil).UpdateIssue(context.Background(), 1, IssueInput{Notes: ptr("x")})
	if err == nil || !strings.Contains(err.Error(), "redirected") {
		t.Errorf("error = %v", err)
	}
}

func TestDownloadDoesNotSendKeyToAnotherOrigin(t *testing.T) {
	storage := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if key := r.Header.Get(apiKeyHeader); key != "" {
			t.Errorf("the API key was sent to another origin")
		}
		io.WriteString(w, "content")
	}))
	defer storage.Close()
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get(apiKeyHeader) != "secret" {
			t.Errorf("the API key was not sent to Redmine")
		}
		http.Redirect(w, r, storage.URL+"/file", http.StatusFound)
	}))
	defer srv.Close()
	body, err := New(srv.URL, "secret", nil).Download(context.Background(), 1)
	if err != nil {
		t.Fatal(err)
	}
	defer body.Close()
	if data, _ := io.ReadAll(body); string(data) != "content" {
		t.Errorf("body = %q", data)
	}
}

func TestErrorResponses(t *testing.T) {
	tests := []struct {
		status int
		body   string
		want   string
	}{
		{401, "", "authentication failed"},
		{403, "<html>secret page</html>", "access denied"},
		{422, `{"errors":["Subject cannot be blank","Tracker is invalid"]}`, "Subject cannot be blank; Tracker is invalid"},
		{500, "<html>trace</html>", "HTTP 500"},
		{200, "<html>login</html>", "Check that the URL points to Redmine"},
	}
	for _, tt := range tests {
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
			w.WriteHeader(tt.status)
			io.WriteString(w, tt.body)
		}))
		_, err := New(srv.URL, "test-key", nil).CurrentUser(context.Background())
		srv.Close()
		if err == nil || !strings.Contains(err.Error(), tt.want) || strings.Contains(err.Error(), "<html>") {
			t.Errorf("status %d: error = %v, want %q", tt.status, err, tt.want)
		}
	}
}

func TestErrorsDoNotShowAPIKey(t *testing.T) {
	const key = "0123456789abcdef/+secret"
	jsonBody := func(v any) string {
		data, _ := json.Marshal(v)
		return string(data)
	}
	tests := []struct {
		name     string
		status   int
		location string
		body     string
		want     string
	}{
		{"JSON errors", 422, "", jsonBody(map[string]any{"errors": []string{"bad key " + key}}), "bad key [REDACTED]"},
		{"raw body", 500, "", "failed for " + key, "HTTP 500"},
		{"redirect", 302, "https://other.example.com/?key=" + key, "", "?key=[REDACTED]"},
		{"escaped redirect", 302, "https://other.example.com/?key=" + url.QueryEscape(key), "", "?key=[REDACTED]"},
		{"unexpected value", 200, "", jsonBody(map[string]any{"user": map[string]any{"id": 1, "created_on": key}}), "[REDACTED]"},
	}
	for _, tt := range tests {
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
			if tt.location != "" {
				w.Header().Set("Location", tt.location)
			}
			w.WriteHeader(tt.status)
			io.WriteString(w, tt.body)
		}))
		_, err := New(srv.URL, key, nil).CurrentUser(context.Background())
		srv.Close()
		if err == nil || strings.Contains(err.Error(), "0123456789abcdef") || !strings.Contains(err.Error(), tt.want) {
			t.Errorf("%s: error = %v, want %q", tt.name, err, tt.want)
		}
	}
}

func TestDownloadRedirectErrorDoesNotShowAPIKey(t *testing.T) {
	const key = "0123456789abcdef"
	closed := httptest.NewServer(http.NotFoundHandler())
	closed.Close()
	for _, location := range []string{closed.URL + "/file?key=" + key, "http://[" + key} {
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
			w.Header().Set("Location", location)
			w.WriteHeader(http.StatusFound)
		}))
		_, err := New(srv.URL, key, nil).Download(context.Background(), 1)
		srv.Close()
		if err == nil || strings.Contains(err.Error(), key) || !strings.Contains(err.Error(), "[REDACTED]") {
			t.Errorf("Location %q: error = %v", location, err)
		}
	}
}

// trust は、テスト用サーバーの証明書を信頼させる。
func trust(c *Client, srv *httptest.Server) *Client {
	c.client.Transport.(*http.Transport).TLSClientConfig = srv.Client().Transport.(*http.Transport).TLSClientConfig
	return c
}

func TestDownloadRejectsUnsafeRedirects(t *testing.T) {
	reached := false
	plain := httptest.NewServer(http.HandlerFunc(func(http.ResponseWriter, *http.Request) { reached = true }))
	defer plain.Close()
	withCredentials := strings.Replace(plain.URL, "http://", "http://bob:hunter2@", 1)

	tests := []struct {
		name  string
		start func(http.Handler) *httptest.Server
		hops  []string
		want  string
	}{
		{"downgrade", httptest.NewTLSServer, []string{plain.URL + "/file"}, "from HTTPS to HTTP"},
		{"downgrade after an HTTPS hop", httptest.NewTLSServer, []string{"/hop", plain.URL + "/file"}, "from HTTPS to HTTP"},
		{"credentials", httptest.NewServer, []string{withCredentials + "/file"}, "user name or password"},
	}
	for _, tt := range tests {
		reached = false
		next := 0
		srv := tt.start(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
			w.Header().Set("Location", tt.hops[next])
			w.WriteHeader(http.StatusFound)
			next++
		}))
		_, err := trust(New(srv.URL, "secret", nil), srv).Download(context.Background(), 1)
		srv.Close()
		if err == nil || !strings.Contains(err.Error(), tt.want) {
			t.Errorf("%s: error = %v, want %q", tt.name, err, tt.want)
		} else if strings.Contains(err.Error(), "bob") || strings.Contains(err.Error(), "hunter2") {
			t.Errorf("%s: the error shows the credentials: %v", tt.name, err)
		}
		if reached {
			t.Errorf("%s: the redirect was followed", tt.name)
		}
	}
}

func TestDownloadFollowsHTTPSRedirectWithinOrigin(t *testing.T) {
	srv := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get(apiKeyHeader) != "secret" {
			t.Errorf("%s: the API key was not sent", r.URL.Path)
		}
		if r.URL.Path != "/file" {
			http.Redirect(w, r, "/file", http.StatusFound)
			return
		}
		io.WriteString(w, "content")
	}))
	defer srv.Close()
	body, err := trust(New(srv.URL, "secret", nil), srv).Download(context.Background(), 1)
	if err != nil {
		t.Fatal(err)
	}
	defer body.Close()
	if data, _ := io.ReadAll(body); string(data) != "content" {
		t.Errorf("body = %q", data)
	}
}

func TestIssueJSONKeepsFieldsFromTheServer(t *testing.T) {
	tests := []struct{ name, fields string }{
		{"values", `"due_date":"2026-02-01","closed_on":"2026-01-02T03:04:05Z","is_private":true`},
		{"false and null", `"due_date":null,"closed_on":null,"is_private":false`},
		{"absent", `"id":1`},
	}
	for _, tt := range tests {
		var in, out map[string]any
		var issue Issue
		source := []byte("{" + tt.fields + "}")
		if err := json.Unmarshal(source, &in); err != nil {
			t.Fatal(err)
		}
		if err := json.Unmarshal(source, &issue); err != nil {
			t.Fatal(err)
		}
		data, err := json.Marshal(issue)
		if err != nil {
			t.Fatal(err)
		}
		if err := json.Unmarshal(data, &out); err != nil {
			t.Fatal(err)
		}
		for _, field := range []string{"due_date", "closed_on", "is_private"} {
			want, wantOK := in[field]
			if got, ok := out[field]; ok != wantOK || got != want {
				t.Errorf("%s: %s = %v (present: %v), want %v (present: %v)", tt.name, field, got, ok, want, wantOK)
			}
		}
	}
}
