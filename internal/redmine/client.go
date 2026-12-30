// Package redmine は Redmine REST API のクライアント。
package redmine

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"time"
)

const (
	apiKeyHeader   = "X-Redmine-API-Key"
	maxPerPage     = 100 // Redmine が 1 回の応答で返す上限
	requestTimeout = 30 * time.Second
	maxErrorBody   = 64 << 10
	maxSearchHits  = 500 // 検索結果の ID を URL に並べるための上限
)

// Client は 1 つの Redmine サーバーと通信する。
type Client struct {
	base   string
	key    string
	client *http.Client
	logf   func(format string, args ...any)
}

// New は正規化済みのベース URL に対するクライアントを作る。
// logf には要求の概要だけを渡し、ヘッダーと本文は渡さない。
func New(baseURL, apiKey string, logf func(string, ...any)) *Client {
	if logf == nil {
		logf = func(string, ...any) {}
	}
	transport := http.DefaultTransport.(*http.Transport).Clone()
	transport.ResponseHeaderTimeout = requestTimeout
	return &Client{
		base:   strings.TrimRight(baseURL, "/"),
		key:    apiKey,
		client: &http.Client{Transport: transport, CheckRedirect: checkRedirect},
		logf:   logf,
	}
}

type followRedirects struct{}

// unsafeRedirectError は、安全でないため従わなかった転送を表す。
// 転送先は認証情報を含みうるため、文に含めない。
type unsafeRedirectError struct{ reason string }

func (e *unsafeRedirectError) Error() string {
	return "refused to follow a redirect " + e.reason
}

// checkRedirect は JSON API の転送を拒む。転送された PUT や POST は GET に
// 変わり、更新されないまま成功に見えるため。添付ファイルの取得では転送に従い、
// 別オリジンへは API キーを送らない。HTTPS から HTTP への転送と、認証情報を
// 含む URL への転送は拒む。
func checkRedirect(req *http.Request, via []*http.Request) error {
	if req.Context().Value(followRedirects{}) == nil {
		return http.ErrUseLastResponse
	}
	if len(via) >= 10 {
		return errors.New("stopped after 10 redirects")
	}
	if via[len(via)-1].URL.Scheme == "https" && req.URL.Scheme != "https" {
		return &unsafeRedirectError{"from HTTPS to HTTP"}
	}
	if req.URL.User != nil {
		return &unsafeRedirectError{"to a URL that contains a user name or password"}
	}
	first := via[0].URL
	if req.URL.Scheme != first.Scheme || req.URL.Host != first.Host {
		req.Header.Del(apiKeyHeader)
	}
	return nil
}

// APIError は Redmine が返したエラー応答。
type APIError struct {
	Status   int
	Messages []string
	Location string
}

func (e *APIError) Error() string {
	var msg string
	switch {
	case e.Location != "":
		return fmt.Sprintf("the server redirected the request to %s. Run 'redmine auth login' with the correct URL", e.Location)
	case e.Status == http.StatusUnauthorized:
		msg = "authentication failed. Check the API key"
	case e.Status == http.StatusForbidden:
		msg = "access denied. Check your Redmine permissions and that the REST API is enabled"
	case e.Status == http.StatusNotFound:
		msg = "not found"
	case e.Status == http.StatusUnprocessableEntity:
		msg = "Redmine rejected the request"
	default:
		msg = "Redmine returned an error"
	}
	msg = fmt.Sprintf("%s (HTTP %d)", msg, e.Status)
	if len(e.Messages) > 0 {
		msg += ": " + strings.Join(e.Messages, "; ")
	}
	return msg
}

// IsNotFound は 404 応答かどうかを返す。
func IsNotFound(err error) bool {
	var apiErr *APIError
	return errors.As(err, &apiErr) && apiErr.Status == http.StatusNotFound
}

func (c *Client) send(ctx context.Context, method, path string, query url.Values, body any) (*http.Response, error) {
	// base に文字列として連結し、サブパスを保つ。
	target := c.base + "/" + path
	if len(query) > 0 {
		target += "?" + query.Encode()
	}
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return nil, err
		}
		reader = bytes.NewReader(data)
	}
	req, err := http.NewRequestWithContext(ctx, method, target, reader)
	if err != nil {
		return nil, c.redact(err)
	}
	req.Header.Set(apiKeyHeader, c.key)
	req.Header.Set("User-Agent", "redmine-cli")
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}

	start, shown := time.Now(), Redact(target, c.key)
	resp, err := c.client.Do(req)
	if err != nil {
		c.logf("%s %s failed after %s", method, shown, time.Since(start).Round(time.Millisecond))
		if errors.Is(err, context.DeadlineExceeded) {
			return nil, fmt.Errorf("request to %s timed out", c.base)
		}
		var unsafe *unsafeRedirectError
		if errors.As(err, &unsafe) {
			return nil, unsafe
		}
		return nil, fmt.Errorf("cannot connect to Redmine: %w", c.redact(err))
	}
	c.logf("%s %s -> %d (%s)", method, shown, resp.StatusCode, time.Since(start).Round(time.Millisecond))
	if resp.StatusCode >= 200 && resp.StatusCode < 300 {
		return resp, nil
	}
	defer resp.Body.Close()
	return nil, c.readError(resp)
}

// readError はエラー応答を読む。応答に API キーが含まれていれば伏せる。
func (c *Client) readError(resp *http.Response) error {
	apiErr := &APIError{Status: resp.StatusCode}
	if resp.StatusCode >= 300 && resp.StatusCode < 400 {
		apiErr.Location = Redact(resp.Header.Get("Location"), c.key)
	}
	var payload struct {
		Errors []string `json:"errors"`
	}
	// JSON でない本文 (HTML のエラー画面など) は表示しない。
	if json.NewDecoder(io.LimitReader(resp.Body, maxErrorBody)).Decode(&payload) == nil {
		for _, message := range payload.Errors {
			apiErr.Messages = append(apiErr.Messages, Redact(message, c.key))
		}
	}
	return apiErr
}

func (c *Client) do(ctx context.Context, method, path string, query url.Values, body, out any) error {
	ctx, cancel := context.WithTimeout(ctx, requestTimeout)
	defer cancel()
	resp, err := c.send(ctx, method, path, query, body)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if out == nil {
		return nil
	}
	if err := json.NewDecoder(resp.Body).Decode(out); err != nil {
		if ctx.Err() != nil {
			return fmt.Errorf("request to %s timed out", c.base)
		}
		return fmt.Errorf("cannot read the response from %s: %w. Check that the URL points to Redmine", c.base, c.redact(err))
	}
	return nil
}

func (c *Client) get(ctx context.Context, path string, query url.Values, out any) error {
	return c.do(ctx, http.MethodGet, path, query, nil, out)
}

// getPages は limit 件になるまでページを読む。limit が 0 なら全件を読む。
func getPages[T any](ctx context.Context, c *Client, path, field string, query url.Values, offset, limit int) ([]T, error) {
	items := []T{}
	for {
		size := maxPerPage
		if limit > 0 {
			size = min(size, limit-len(items))
		}
		q := url.Values{}
		for k, v := range query {
			q[k] = v
		}
		q.Set("limit", strconv.Itoa(size))
		q.Set("offset", strconv.Itoa(offset))

		var page map[string]json.RawMessage
		if err := c.get(ctx, path, q, &page); err != nil {
			return nil, err
		}
		var batch []T
		if err := json.Unmarshal(page[field], &batch); err != nil {
			return nil, fmt.Errorf("cannot read %q in the response from %s: %w", field, c.base, c.redact(err))
		}
		var total int
		if raw, ok := page["total_count"]; ok {
			if err := json.Unmarshal(raw, &total); err != nil {
				return nil, fmt.Errorf("cannot read %q in the response from %s: %w", "total_count", c.base, c.redact(err))
			}
		}
		items = append(items, batch...)
		offset += len(batch)
		if len(batch) == 0 || offset >= total || (limit > 0 && len(items) >= limit) {
			return items, nil
		}
	}
}

// IssueFilter はチケット一覧の条件。空の項目は送らない。
type IssueFilter struct {
	AssignedToID string
	AuthorID     string
	StatusID     string
	ProjectID    string
	PriorityID   string
	VersionID    string
	Sort         string
	Limit        int
	Offset       int
}

// Values は Redmine の問い合わせ引数を返す。件数の指定は含めない。
func (f IssueFilter) Values() url.Values {
	q := url.Values{}
	for name, value := range map[string]string{
		"assigned_to_id":   f.AssignedToID,
		"author_id":        f.AuthorID,
		"status_id":        f.StatusID,
		"project_id":       f.ProjectID,
		"priority_id":      f.PriorityID,
		"fixed_version_id": f.VersionID,
		"sort":             f.Sort,
	} {
		if value != "" {
			q.Set(name, value)
		}
	}
	return q
}

// Issues は条件に合うチケットを返す。
func (c *Client) Issues(ctx context.Context, f IssueFilter) ([]Issue, error) {
	return getPages[Issue](ctx, c, "issues.json", "issues", f.Values(), f.Offset, f.Limit)
}

// SearchIssues は件名と説明などを検索し、条件に合うチケットを返す。
// /search.json は担当者やステータスで絞り込めないため、見つかった ID を
// /issues.json の条件に渡す。該当が多く一部だけを対象にしたときは
// truncated を true にする。
func (c *Client) SearchIssues(ctx context.Context, text string, f IssueFilter) (issues []Issue, truncated bool, err error) {
	type hit struct {
		ID   int    `json:"id"`
		Type string `json:"type"`
	}
	query := url.Values{"q": {text}, "issues": {"1"}}
	hits, err := getPages[hit](ctx, c, "search.json", "results", query, 0, maxSearchHits+1)
	if err != nil {
		return nil, false, err
	}
	if len(hits) > maxSearchHits {
		hits, truncated = hits[:maxSearchHits], true
	}
	var ids []string
	for _, h := range hits {
		if strings.HasPrefix(h.Type, "issue") {
			ids = append(ids, strconv.Itoa(h.ID))
		}
	}
	if len(ids) == 0 {
		return []Issue{}, truncated, nil
	}
	q := f.Values()
	q.Set("issue_id", strings.Join(ids, ","))
	issues, err = getPages[Issue](ctx, c, "issues.json", "issues", q, f.Offset, f.Limit)
	return issues, truncated, err
}

// Issue は添付ファイルと履歴を含む 1 件のチケットを返す。
func (c *Client) Issue(ctx context.Context, id int) (*Issue, error) {
	var out struct{ Issue *Issue }
	query := url.Values{"include": {"attachments,journals"}}
	if err := c.get(ctx, fmt.Sprintf("issues/%d.json", id), query, &out); err != nil {
		return nil, notFound(err, "issue", id)
	}
	if out.Issue == nil {
		return nil, errors.New("the response does not contain an issue")
	}
	return out.Issue, nil
}

type issueBody struct {
	Issue IssueInput `json:"issue"`
}

// CreateIssue はチケットを作成する。
func (c *Client) CreateIssue(ctx context.Context, in IssueInput) (*Issue, error) {
	var out struct{ Issue *Issue }
	if err := c.do(ctx, http.MethodPost, "issues.json", nil, issueBody{in}, &out); err != nil {
		return nil, err
	}
	if out.Issue == nil {
		return nil, errors.New("the response does not contain an issue")
	}
	return out.Issue, nil
}

// UpdateIssue は in に指定した項目だけを更新する。
func (c *Client) UpdateIssue(ctx context.Context, id int, in IssueInput) error {
	err := c.do(ctx, http.MethodPut, fmt.Sprintf("issues/%d.json", id), nil, issueBody{in}, nil)
	return notFound(err, "issue", id)
}

// CurrentUser は API キーの持ち主を返す。
func (c *Client) CurrentUser(ctx context.Context) (*User, error) {
	var out struct{ User *User }
	if err := c.get(ctx, "users/current.json", nil, &out); err != nil {
		return nil, err
	}
	if out.User == nil || out.User.ID == 0 {
		return nil, errors.New("the response does not contain a user. Check that the URL points to Redmine")
	}
	return out.User, nil
}

// Users は limit 件までのユーザーを返す。limit が 0 なら全件を返す。
func (c *Client) Users(ctx context.Context, limit int) ([]User, error) {
	return getPages[User](ctx, c, "users.json", "users", nil, 0, limit)
}

// Projects は参照できる全プロジェクトを返す。
func (c *Client) Projects(ctx context.Context) ([]Project, error) {
	return getPages[Project](ctx, c, "projects.json", "projects", nil, 0, 0)
}

func getList[T any](ctx context.Context, c *Client, path, field string) ([]T, error) {
	var out map[string]json.RawMessage
	if err := c.get(ctx, path, nil, &out); err != nil {
		return nil, err
	}
	items := []T{}
	if err := json.Unmarshal(out[field], &items); err != nil {
		return nil, fmt.Errorf("cannot read %q in the response from %s: %w", field, c.base, c.redact(err))
	}
	return items, nil
}

// Statuses はチケットのステータスを返す。
func (c *Client) Statuses(ctx context.Context) ([]Status, error) {
	return getList[Status](ctx, c, "issue_statuses.json", "issue_statuses")
}

// Priorities はチケットの優先度を返す。
func (c *Client) Priorities(ctx context.Context) ([]Named, error) {
	return getList[Named](ctx, c, "enumerations/issue_priorities.json", "issue_priorities")
}

// Trackers はトラッカーを返す。
func (c *Client) Trackers(ctx context.Context) ([]Named, error) {
	return getList[Named](ctx, c, "trackers.json", "trackers")
}

// Versions はプロジェクトの対象バージョンを返す。
func (c *Client) Versions(ctx context.Context, project string) ([]Version, error) {
	versions, err := getList[Version](ctx, c, "projects/"+url.PathEscape(project)+"/versions.json", "versions")
	if IsNotFound(err) {
		return nil, fmt.Errorf("project %q not found", project)
	}
	return versions, err
}

// Attachment は添付ファイルの情報を返す。
func (c *Client) Attachment(ctx context.Context, id int) (*Attachment, error) {
	var out struct{ Attachment *Attachment }
	if err := c.get(ctx, fmt.Sprintf("attachments/%d.json", id), nil, &out); err != nil {
		return nil, notFound(err, "attachment", id)
	}
	if out.Attachment == nil {
		return nil, errors.New("the response does not contain an attachment")
	}
	return out.Attachment, nil
}

// Download は添付ファイルの本文を返す。呼び出し側が閉じる。
// content_url は Redmine の設定次第で別ホストを指すため使わない。
func (c *Client) Download(ctx context.Context, id int) (io.ReadCloser, error) {
	ctx = context.WithValue(ctx, followRedirects{}, true)
	resp, err := c.send(ctx, http.MethodGet, fmt.Sprintf("attachments/download/%d", id), nil, nil)
	if err != nil {
		return nil, notFound(err, "attachment", id)
	}
	return resp.Body, nil
}

func notFound(err error, kind string, id int) error {
	if IsNotFound(err) {
		return fmt.Errorf("%s #%d not found", kind, id)
	}
	return err
}
