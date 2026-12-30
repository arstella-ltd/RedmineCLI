package output

import (
	"bytes"
	"strings"
	"testing"
	"time"

	"github.com/mattn/go-runewidth"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
)

func TestTableAlignsWideCharacters(t *testing.T) {
	var b bytes.Buffer
	table := Table{Header: []string{"ID", "NAME", "X"}, Rows: [][]string{{"1", "日本語", "a"}, {"2", "abc", "b"}}}
	if err := table.Render(&b, 0); err != nil {
		t.Fatal(err)
	}
	want := "ID  NAME    X\n1   日本語  a\n2   abc     b\n"
	if b.String() != want {
		t.Errorf("got:\n%s\nwant:\n%s", b.String(), want)
	}
}

func TestTableFitsTerminalButNotPipe(t *testing.T) {
	long := strings.Repeat("長い件名", 30)
	table := Table{Header: []string{"ID", "SUBJECT", "STATUS"}, Rows: [][]string{{"1", long, "New"}}}
	var tty, pipe bytes.Buffer
	if err := table.Render(&tty, 60); err != nil {
		t.Fatal(err)
	}
	if err := table.Render(&pipe, 0); err != nil {
		t.Fatal(err)
	}
	for _, line := range strings.Split(tty.String(), "\n") {
		if w := runewidth.StringWidth(line); w > 60 {
			t.Errorf("line width = %d: %s", w, line)
		}
	}
	if !strings.Contains(tty.String(), "New") {
		t.Error("the last column is missing")
	}
	if !strings.Contains(pipe.String(), long) {
		t.Error("the value was truncated without a terminal")
	}
}

func TestControlCharactersAreRemoved(t *testing.T) {
	if got := Line("a\x1b]0;title\x07\nb\u009bc"); got != "a]0;title bc" {
		t.Errorf("Line() = %q", got)
	}
	if got := Text("a\r\n\tb\x1b[31m"); got != "a\n\tb[31m" {
		t.Errorf("Text() = %q", got)
	}
}

func TestJSONIsNotWrappedOrEscaped(t *testing.T) {
	value := strings.Repeat("a <b> & 日本語 ", 50)
	var b bytes.Buffer
	if err := JSON(&b, map[string]string{"v": value}); err != nil {
		t.Fatal(err)
	}
	if want := "{\n  \"v\": \"" + value + "\"\n}\n"; b.String() != want {
		t.Errorf("got %q", b.String())
	}
}

func TestTime(t *testing.T) {
	now := time.Date(2026, 1, 31, 12, 0, 0, 0, time.UTC)
	for d, want := range map[time.Duration]string{
		30 * time.Second:     "less than a minute ago",
		time.Minute:          "about 1 minute ago",
		5 * time.Hour:        "about 5 hours ago",
		29 * 24 * time.Hour:  "about 29 days ago",
		60 * 24 * time.Hour:  "about 2 months ago",
		800 * 24 * time.Hour: "about 2 years ago",
	} {
		if got := Time(now.Add(-d), now, config.TimeRelative); got != want {
			t.Errorf("%s: %q, want %q", d, got, want)
		}
	}
	if got := Time(now, now, config.TimeUTC); got != "2026-01-31 12:00:00 UTC" {
		t.Errorf("utc = %q", got)
	}
}
