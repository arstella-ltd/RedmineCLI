package redmine

import (
	"encoding/json"
	"strings"
	"time"
)

// Named は Redmine が返す id と name の組。
type Named struct {
	ID   int    `json:"id"`
	Name string `json:"name"`
}

// Optional はサーバーが返した項目。項目がない場合と null の場合を区別し、
// JSON へ出力するときに元の状態を保つ。
type Optional[T any] struct {
	Present bool
	Value   *T // null のとき nil
}

func (o *Optional[T]) UnmarshalJSON(data []byte) error {
	o.Present = true
	return json.Unmarshal(data, &o.Value)
}

func (o Optional[T]) MarshalJSON() ([]byte, error) { return json.Marshal(o.Value) }

// IsZero は、サーバーが返さなかった項目を omitzero で省くために使う。
func (o Optional[T]) IsZero() bool { return !o.Present }

// Get は値を返す。項目がないか null のときはゼロ値を返す。
func (o Optional[T]) Get() T {
	if o.Value == nil {
		var zero T
		return zero
	}
	return *o.Value
}

type Issue struct {
	ID             int                 `json:"id"`
	Subject        string              `json:"subject"`
	Description    string              `json:"description,omitempty"`
	Project        *Named              `json:"project,omitempty"`
	Tracker        *Named              `json:"tracker,omitempty"`
	Status         *Status             `json:"status,omitempty"`
	Priority       *Named              `json:"priority,omitempty"`
	Author         *Named              `json:"author,omitempty"`
	AssignedTo     *Named              `json:"assigned_to,omitempty"`
	FixedVersion   *Named              `json:"fixed_version,omitempty"`
	Parent         json.RawMessage     `json:"parent,omitempty"`
	StartDate      string              `json:"start_date,omitempty"`
	DueDate        Optional[string]    `json:"due_date,omitzero"`
	DoneRatio      int                 `json:"done_ratio"`
	EstimatedHours *float64            `json:"estimated_hours,omitempty"`
	IsPrivate      *bool               `json:"is_private,omitempty"`
	CustomFields   json.RawMessage     `json:"custom_fields,omitempty"`
	CreatedOn      time.Time           `json:"created_on"`
	UpdatedOn      time.Time           `json:"updated_on"`
	ClosedOn       Optional[time.Time] `json:"closed_on,omitzero"`
	Attachments    []Attachment        `json:"attachments,omitempty"`
	Journals       []Journal           `json:"journals,omitempty"`
}

type Journal struct {
	ID        int             `json:"id"`
	User      *Named          `json:"user,omitempty"`
	Notes     string          `json:"notes,omitempty"`
	CreatedOn time.Time       `json:"created_on"`
	Details   []JournalDetail `json:"details,omitempty"`
}

type JournalDetail struct {
	Property string  `json:"property"`
	Name     string  `json:"name"`
	OldValue *string `json:"old_value,omitempty"`
	NewValue *string `json:"new_value,omitempty"`
}

type Attachment struct {
	ID          int       `json:"id"`
	Filename    string    `json:"filename"`
	Filesize    int64     `json:"filesize"`
	ContentType string    `json:"content_type,omitempty"`
	Description string    `json:"description,omitempty"`
	ContentURL  string    `json:"content_url"`
	Author      *Named    `json:"author,omitempty"`
	CreatedOn   time.Time `json:"created_on"`
}

// User に api_key を追加しない。/users/current.json は本人の API キーを返すため、
// 読み込むと出力に混ざりうる。
type User struct {
	ID        int        `json:"id"`
	Login     string     `json:"login,omitempty"`
	FirstName string     `json:"firstname,omitempty"`
	LastName  string     `json:"lastname,omitempty"`
	Mail      string     `json:"mail,omitempty"`
	CreatedOn *time.Time `json:"created_on,omitempty"`
}

// DisplayName は表示用の氏名を返す。氏名がなければログイン名を返す。
func (u User) DisplayName() string {
	if name := strings.TrimSpace(u.FirstName + " " + u.LastName); name != "" {
		return name
	}
	return u.Login
}

type Project struct {
	ID          int        `json:"id"`
	Name        string     `json:"name"`
	Identifier  string     `json:"identifier"`
	Description string     `json:"description,omitempty"`
	IsPublic    *bool      `json:"is_public,omitempty"`
	CreatedOn   *time.Time `json:"created_on,omitempty"`
	UpdatedOn   *time.Time `json:"updated_on,omitempty"`
}

type Status struct {
	ID       int    `json:"id"`
	Name     string `json:"name"`
	IsClosed *bool  `json:"is_closed,omitempty"`
}

// Closed は終了ステータスかどうかを返す。サーバーが返さないときは false。
func (s *Status) Closed() bool {
	return s != nil && s.IsClosed != nil && *s.IsClosed
}

type Version struct {
	ID      int    `json:"id"`
	Name    string `json:"name"`
	Status  string `json:"status,omitempty"`
	DueDate string `json:"due_date,omitempty"`
}

// Ref は別の項目への参照を更新する値。JSON では ID、または参照を外す空文字列になる。
// 更新しない場合は *Ref を nil にする。
type Ref struct{ id int }

// RefTo は ID を参照する値を返す。
func RefTo(id int) *Ref { return &Ref{id} }

// ClearRef は参照を外す値を返す。
func ClearRef() *Ref { return &Ref{} }

func (r Ref) MarshalJSON() ([]byte, error) {
	if r.id == 0 {
		return []byte(`""`), nil
	}
	return json.Marshal(r.id)
}

// IssueInput は作成と部分更新で送る項目。nil は「送らない」、nil 以外は 0 や
// 空文字列でも「その値にする」を表す。
type IssueInput struct {
	ProjectID      *int    `json:"project_id,omitempty"`
	TrackerID      *int    `json:"tracker_id,omitempty"`
	Subject        *string `json:"subject,omitempty"`
	Description    *string `json:"description,omitempty"`
	StatusID       *int    `json:"status_id,omitempty"`
	PriorityID     *int    `json:"priority_id,omitempty"`
	AssignedToID   *Ref    `json:"assigned_to_id,omitempty"`
	FixedVersionID *Ref    `json:"fixed_version_id,omitempty"`
	DoneRatio      *int    `json:"done_ratio,omitempty"`
	Notes          *string `json:"notes,omitempty"`
}

// Empty は送る項目がないことを返す。
func (in IssueInput) Empty() bool { return in == IssueInput{} }
