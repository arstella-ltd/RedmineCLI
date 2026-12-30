package config

import (
	"maps"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/goccy/go-yaml"
)

func TestNormalizeURL(t *testing.T) {
	valid := map[string]string{
		"https://Example.com/":                "https://example.com",
		"HTTPS://example.com:443/Redmine//":   "https://example.com/Redmine",
		"http://example.com:3000/redmine?x=1": "http://example.com:3000/redmine",
		" http://[::1]:80/ ":                  "http://[::1]",
	}
	for in, want := range valid {
		if got, err := NormalizeURL(in); err != nil || got != want {
			t.Errorf("NormalizeURL(%q) = %q, %v; want %q", in, got, err, want)
		}
	}
	for _, in := range []string{"", "example.com", "ftp://example.com", "https://", "https://user:pw@example.com"} {
		if got, err := NormalizeURL(in); err == nil {
			t.Errorf("NormalizeURL(%q) = %q, want an error", in, got)
		}
	}
}

func TestDir(t *testing.T) {
	override := t.TempDir()
	env := map[string]string{"REDMINE_CONFIG_DIR": override, "APPDATA": `C:\Data`, "HOME": "/home/u"}
	getenv := func(k string) string { return env[k] }
	if got, _ := Dir(getenv); got != override {
		t.Errorf("Dir() = %q, want the override %q", got, override)
	}
	delete(env, "REDMINE_CONFIG_DIR")
	want := filepath.Join("/home/u", ".config", "redmine")
	if runtime.GOOS == "windows" {
		want = `C:\Data\redmine`
	}
	if got, _ := Dir(getenv); got != want {
		t.Errorf("Dir() = %q, want %q", got, want)
	}
}

func TestLoadRejectsLegacyConfigWithoutChangingIt(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	path := filepath.Join(s.Dir, "config.yml")
	legacy := "currentProfile: default\nprofiles:\n  default:\n    url: https://example.com\n    apiKey: c2VjcmV0\n"
	if err := os.WriteFile(path, []byte(legacy), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := s.Load(); err == nil || !strings.Contains(err.Error(), "earlier .NET version") {
		t.Errorf("Load() error = %v", err)
	}
	if got, _ := os.ReadFile(path); string(got) != legacy {
		t.Error("the legacy file was changed")
	}
}

func TestParseErrorDoesNotShowFileContent(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	path := filepath.Join(s.Dir, "credentials.yml")
	if err := os.WriteFile(path, []byte("profiles:\n  default: {api_key: top-secret\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	_, err := s.Credential("default")
	if err == nil || strings.Contains(err.Error(), "top-secret") {
		t.Errorf("Credential() error = %v", err)
	}
}

func TestInvalidAuthStorageIsRejected(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	data := "current_profile: a\nprofiles:\n  a: {url: https://example.com, auth_storage: plain}\n"
	if err := os.WriteFile(filepath.Join(s.Dir, "config.yml"), []byte(data), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := s.Load(); err == nil {
		t.Error("Load() succeeded")
	}
}

func TestCredentialLifecycle(t *testing.T) {
	s := Store{Dir: filepath.Join(t.TempDir(), "new")}
	a, b := Account("https://example.com", "a"), Account("https://example.com", "b")
	for account, key := range map[string]string{a: "key-a", b: "123456"} {
		if err := s.SetCredential(account, key); err != nil {
			t.Fatal(err)
		}
	}
	if got, _ := s.Credential(b); got != "123456" {
		t.Errorf("Credential(b) = %q", got)
	}
	if ok, err := s.DeleteCredential(a); !ok || err != nil {
		t.Errorf("DeleteCredential(a) = %v, %v", ok, err)
	}
	if got, _ := s.Credential(a); got != "" {
		t.Errorf("Credential(a) = %q after deletion", got)
	}
	if ok, err := s.DeleteCredential(b); !ok || err != nil {
		t.Errorf("DeleteCredential(b) = %v, %v", ok, err)
	}
	if entries, _ := os.ReadDir(s.Dir); len(entries) != 0 {
		t.Errorf("files remain: %v", entries)
	}
}

// 形式を変えると、同じファイルを読む C#、Rust、Blood 版でログインが失われる。
func TestCredentialsFileFormatIsShared(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	path := filepath.Join(s.Dir, "credentials.yml")
	// 引用符の有無は実装ごとに違う。
	for _, text := range []string{
		"profiles:\n  https://example.com:3000/redmine|work:\n    api_key: secret\n",
		"profiles:\n  \"https://example.com:3000/redmine|work\":\n    api_key: \"secret\"\n",
	} {
		if err := os.WriteFile(path, []byte(text), 0o600); err != nil {
			t.Fatal(err)
		}
		if got, err := s.Credential(Account("https://example.com:3000/redmine", "work")); err != nil || got != "secret" {
			t.Errorf("Credential() = %q, %v for\n%s", got, err, text)
		}
	}

	if err := s.SetCredential(Account("https://example.com", "other"), "123"); err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var got map[string]map[string]map[string]any
	if err := yaml.Unmarshal(data, &got); err != nil {
		t.Fatal(err)
	}
	want := map[string]string{"https://example.com:3000/redmine|work": "secret", "https://example.com|other": "123"}
	keys := map[string]string{}
	for account, entry := range got["profiles"] {
		key, ok := entry["api_key"].(string)
		if !ok || len(entry) != 1 {
			t.Errorf("%s = %v, want only a string api_key", account, entry)
		}
		keys[account] = key
	}
	if len(got) != 1 || !maps.Equal(keys, want) {
		t.Errorf("credentials.yml =\n%s", data)
	}
}

func TestDeleteProfileCredentials(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	keep, old, other := Account("https://new.example.com", "work"), Account("https://old.example.com", "work"), Account("https://old.example.com", "a|work")
	// "work" は、プロファイル名だけで引く以前の形式。
	for _, account := range []string{keep, old, other, "work"} {
		if err := s.SetCredential(account, "k"); err != nil {
			t.Fatal(err)
		}
	}
	if ok, err := s.DeleteProfileCredentials("work", keep); !ok || err != nil {
		t.Errorf("DeleteProfileCredentials() = %v, %v", ok, err)
	}
	for account, want := range map[string]string{keep: "k", other: "k", old: "", "work": ""} {
		if got, err := s.Credential(account); err != nil || got != want {
			t.Errorf("Credential(%s) = %q, %v; want %q", account, got, err, want)
		}
	}
}

func TestLoadNormalizesProfileURL(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	data := "current_profile: a\nprofiles:\n  a: {url: 'https://Example.com/redmine/', auth_storage: file}\n"
	if err := os.WriteFile(filepath.Join(s.Dir, "config.yml"), []byte(data), 0o600); err != nil {
		t.Fatal(err)
	}
	if cfg, err := s.Load(); err != nil || cfg.Profiles["a"].URL != "https://example.com/redmine" {
		t.Errorf("Load() = %+v, %v", cfg, err)
	}
}
