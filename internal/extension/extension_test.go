package extension

import (
	"bytes"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
	"testing"
)

// TestMain は、拡張機能として起動されたときに受け取った引数を出力する。
func TestMain(m *testing.M) {
	if os.Getenv("EXTENSION_HELPER") == "1" {
		json.NewEncoder(os.Stdout).Encode(os.Args[1:])
		os.Exit(7)
	}
	os.Exit(m.Run())
}

func install(t *testing.T, dir, name string) string {
	t.Helper()
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	src, err := os.Open(exe)
	if err != nil {
		t.Fatal(err)
	}
	defer src.Close()
	path := filepath.Join(dir, name)
	dst, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY, 0o755)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := io.Copy(dst, src); err != nil {
		t.Fatal(err)
	}
	if err := dst.Close(); err != nil {
		t.Fatal(err)
	}
	return path
}

func helperEnv() []string {
	return append(os.Environ(), "EXTENSION_HELPER=1", "SECRET=leaked")
}

var trickyArgs = []string{"plain", "two words", "", `say "hi"`, `C:\dir\`, "a&echo injected", "%SECRET%", "x|y>z", "^caret", "!SECRET!", "日本語", "--json"}

func TestRunPassesArgumentsAndExitCode(t *testing.T) {
	path := install(t, t.TempDir(), "redmine-echo")
	var out bytes.Buffer
	args := append([]string{`a\"b`}, trickyArgs...)
	code, err := Run(path, args, helperEnv(), nil, &out, os.Stderr)
	if err != nil || code != 7 {
		t.Fatalf("code = %d, %v; want 7", code, err)
	}
	checkArgs(t, out.Bytes(), args)
}

func TestRunPassesArgumentsToBatchFile(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("batch files are specific to Windows")
	}
	dir := filepath.Join(t.TempDir(), "with space")
	if err := os.Mkdir(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	install(t, dir, "helper")
	path := filepath.Join(dir, "redmine-echo.cmd")
	if err := os.WriteFile(path, []byte("@\"%~dp0helper.exe\" %*\r\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	var out bytes.Buffer
	code, err := Run(path, trickyArgs, helperEnv(), nil, &out, os.Stderr)
	if err != nil || code != 7 {
		t.Fatalf("code = %d, %v; want 7. Output: %s", code, err, out.String())
	}
	checkArgs(t, out.Bytes(), trickyArgs)

	// 奇数個の " は受け取る側で解釈が分かれるが、別のコマンドは実行されない。
	out.Reset()
	if _, err := Run(path, []string{`"&echo injected`, "%SECRET%"}, helperEnv(), nil, &out, os.Stderr); err != nil {
		t.Fatal(err)
	}
	if s := out.String(); strings.Count(s, "\n") != 1 || strings.Contains(s, "leaked") {
		t.Errorf("an argument was interpreted by cmd.exe: %q", s)
	}
	if _, err := Run(path, []string{"a\nb"}, helperEnv(), nil, io.Discard, io.Discard); err == nil {
		t.Error("an argument with a line break was accepted")
	}
}

func checkArgs(t *testing.T, data []byte, want []string) {
	t.Helper()
	var got []string
	if err := json.Unmarshal(data, &got); err != nil {
		t.Fatalf("output = %q: %v", data, err)
	}
	if !slices.Equal(got, want) {
		t.Errorf("args = %q\nwant   %q", got, want)
	}
}

func TestFind(t *testing.T) {
	first, second := t.TempDir(), t.TempDir()
	want := install(t, first, "redmine-echo")
	install(t, second, "redmine-echo")
	if got := Find("echo", []string{first, second}); got != want {
		t.Errorf("Find() = %q, want %q", got, want)
	}
	for _, name := range []string{"missing", "", ".", `..\redmine-echo`, "../redmine-echo", "a/b"} {
		if got := Find(name, []string{first}); got != "" {
			t.Errorf("Find(%q) = %q", name, got)
		}
	}
}

func TestSearchDirsSkipsRelativePath(t *testing.T) {
	abs := t.TempDir()
	path := strings.Join([]string{".", "bin", abs}, string(os.PathListSeparator))
	dirs := SearchDirs(func(k string) string {
		if k == "PATH" {
			return path
		}
		return ""
	})
	if slices.Contains(dirs, ".") || slices.Contains(dirs, "bin") || !slices.Contains(dirs, abs) {
		t.Errorf("SearchDirs() = %q", dirs)
	}
}
