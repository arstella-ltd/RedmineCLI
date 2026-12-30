package auth

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
)

type fakeKeyring struct {
	items map[string]string
	err   error
}

func (k *fakeKeyring) Get(service, account string) (string, error) {
	if k.err != nil {
		return "", k.err
	}
	v, ok := k.items[service+"/"+account]
	if !ok {
		return "", ErrNotFound
	}
	return v, nil
}

func (k *fakeKeyring) Set(service, account, secret string) error {
	if k.err != nil {
		return k.err
	}
	k.items[service+"/"+account] = secret
	return nil
}

func (k *fakeKeyring) Delete(service, account string) error {
	if k.err != nil {
		return k.err
	}
	if _, ok := k.items[service+"/"+account]; !ok {
		return ErrNotFound
	}
	delete(k.items, service+"/"+account)
	return nil
}

const url = "https://example.com/redmine"

func setup(t *testing.T) (Manager, *fakeKeyring, map[string]string, *config.Config) {
	t.Helper()
	ring, env := &fakeKeyring{items: map[string]string{}}, map[string]string{}
	m := Manager{Store: config.Store{Dir: t.TempDir()}, Keyring: ring, Getenv: func(k string) string { return env[k] }}
	cfg, err := m.Store.Load()
	if err != nil {
		t.Fatal(err)
	}
	return m, ring, env, cfg
}

func save(t *testing.T, m Manager, cfg *config.Config, storage config.Storage, url, key string) {
	t.Helper()
	if err := m.Save(cfg, "work", config.Profile{URL: url, AuthStorage: storage}, key); err != nil {
		t.Fatal(err)
	}
}

func TestEnvironmentHasPriorityAndIsNotStored(t *testing.T) {
	for _, storage := range []config.Storage{config.StorageKeyring, config.StorageFile} {
		m, _, env, cfg := setup(t)
		save(t, m, cfg, storage, url, "stored")
		env["REDMINE_API_KEY"] = "from-env"
		s, err := m.Resolve(cfg)
		if err != nil || s.APIKey != "from-env" || s.Source != SourceEnv || s.Profile.URL != url {
			t.Errorf("%s: session = %+v, %v", storage, s, err)
		}
		delete(env, "REDMINE_API_KEY")
		s, err = m.Resolve(cfg)
		if err != nil || s.APIKey != "stored" || string(s.Source) != string(storage) {
			t.Errorf("%s: session = %+v, %v", storage, s, err)
		}
	}
}

func TestKeyringAccountContainsURLAndProfile(t *testing.T) {
	m, ring, _, cfg := setup(t)
	save(t, m, cfg, config.StorageKeyring, url, "secret")
	if got := ring.items["redmine-cli/https://example.com/redmine|work"]; got != "secret" {
		t.Errorf("items = %v", ring.items)
	}
	files, _ := filepath.Glob(filepath.Join(m.Store.Dir, "*"))
	for _, f := range files {
		if data, _ := os.ReadFile(f); strings.Contains(string(data), "secret") {
			t.Errorf("%s contains the API key", f)
		}
	}
}

func TestLockedKeyringDoesNotFallBackToFile(t *testing.T) {
	m, ring, _, cfg := setup(t)
	save(t, m, cfg, config.StorageKeyring, url, "secret")
	// 平文のキーが残っていても、キーリングのプロファイルでは使わない。
	if err := m.Store.SetCredential(config.Account(url, "work"), "plain"); err != nil {
		t.Fatal(err)
	}
	ring.err = errors.New("locked")
	if s, err := m.Resolve(cfg); err == nil || !strings.Contains(err.Error(), "locked") {
		t.Errorf("session = %+v, %v", s, err)
	}
	ring.err, ring.items = nil, map[string]string{}
	var missing *NotLoggedInError
	if s, err := m.Resolve(cfg); !errors.As(err, &missing) {
		t.Errorf("session = %+v, %v", s, err)
	}
}

func TestSaveDoesNotFallBackToFile(t *testing.T) {
	m, ring, _, cfg := setup(t)
	ring.err = errors.New("locked")
	if err := m.Save(cfg, "work", config.Profile{URL: url, AuthStorage: config.StorageKeyring}, "secret"); err == nil {
		t.Fatal("Save() succeeded")
	}
	if files, _ := filepath.Glob(filepath.Join(m.Store.Dir, "*")); len(files) != 0 {
		t.Errorf("files were written: %v", files)
	}
}

func TestChangingStorageRemovesPreviousKey(t *testing.T) {
	m, ring, _, cfg := setup(t)
	save(t, m, cfg, config.StorageKeyring, url, "one")
	save(t, m, cfg, config.StorageFile, url, "two")
	if len(ring.items) != 0 {
		t.Errorf("the keyring still has %v", ring.items)
	}
	save(t, m, cfg, config.StorageKeyring, url, "three")
	if key, _ := m.Store.Credential(config.Account(url, "work")); key != "" {
		t.Error("credentials.yml still has the API key")
	}
	save(t, m, cfg, config.StorageKeyring, "https://other.example.com", "four")
	if len(ring.items) != 1 {
		t.Errorf("the key for the previous URL remains: %v", ring.items)
	}
	save(t, m, cfg, config.StorageFile, url, "five")
	save(t, m, cfg, config.StorageFile, "https://other.example.com", "six")
	if key, _ := m.Store.Credential(config.Account(url, "work")); key != "" {
		t.Error("the plaintext key for the previous URL remains")
	}
	if s, err := m.Resolve(cfg); err != nil || s.APIKey != "six" {
		t.Errorf("session = %+v, %v", s, err)
	}
}

func TestPlaintextKeyIsNotUsedForAnotherURL(t *testing.T) {
	// 別の接続先のキーと、接続先が分からない以前の形式のキーは使わない。
	for _, account := range []string{config.Account("https://other.example.com", "work"), "work"} {
		m, _, _, cfg := setup(t)
		save(t, m, cfg, config.StorageFile, url, "old")
		if err := m.Store.SetCredential(account, "new"); err != nil {
			t.Fatal(err)
		}
		// 新しい接続先のキーを書いた後、config.yml を保存する前に中断した状態。
		if s, err := m.Resolve(cfg); err != nil || s.APIKey != "old" {
			t.Errorf("%s: session = %+v, %v", account, s, err)
		}
		if _, err := m.Store.DeleteCredential(config.Account(url, "work")); err != nil {
			t.Fatal(err)
		}
		var missing *NotLoggedInError
		if s, err := m.Resolve(cfg); !errors.As(err, &missing) || strings.Contains(err.Error(), "new") {
			t.Errorf("%s: session = %+v, %v", account, s, err)
		}
	}
}

func TestFailedConfigSaveRestoresPlaintextKey(t *testing.T) {
	for _, tt := range []struct {
		loggedIn bool
		target   string
	}{{true, "https://other.example.com"}, {true, url}, {false, url}} {
		m, _, _, cfg := setup(t)
		if tt.loggedIn {
			save(t, m, cfg, config.StorageFile, url, "old")
		}
		// 同名のディレクトリを置いて、config.yml への置き換えを失敗させる。
		path := filepath.Join(m.Store.Dir, "config.yml")
		before, _ := os.ReadFile(path)
		os.Remove(path)
		if err := os.Mkdir(path, 0o700); err != nil {
			t.Fatal(err)
		}
		err := m.Save(cfg, "work", config.Profile{URL: tt.target, AuthStorage: config.StorageFile}, "new")
		if err == nil || strings.Contains(err.Error(), "remains") {
			t.Errorf("Save() error = %v", err)
		}
		if err := os.Remove(path); err != nil {
			t.Fatal(err)
		}

		if data, _ := os.ReadFile(filepath.Join(m.Store.Dir, "credentials.yml")); strings.Contains(string(data), "new") {
			t.Errorf("%+v: the new key remains", tt)
		}
		if !tt.loggedIn {
			if files, _ := filepath.Glob(filepath.Join(m.Store.Dir, "*")); len(files) != 0 {
				t.Errorf("files remain: %v", files)
			}
			continue
		}
		if err := os.WriteFile(path, before, 0o600); err != nil {
			t.Fatal(err)
		}
		if cfg, err = m.Store.Load(); err != nil {
			t.Fatal(err)
		}
		if s, err := m.Resolve(cfg); err != nil || s.APIKey != "old" || s.Profile.URL != url {
			t.Errorf("the previous login does not work: %+v, %v", s, err)
		}
	}
}

func TestURLOverrideNeedsAPIKeyFromEnvironment(t *testing.T) {
	m, _, env, cfg := setup(t)
	save(t, m, cfg, config.StorageKeyring, url, "stored")
	env["REDMINE_URL"] = "https://other.example.com/"
	if s, err := m.Resolve(cfg); err != nil || s.Profile.URL != url {
		t.Errorf("the stored key would be sent to another host: %+v, %v", s, err)
	}
	env["REDMINE_API_KEY"] = "from-env"
	if s, err := m.Resolve(cfg); err != nil || s.Profile.URL != "https://other.example.com" {
		t.Errorf("session = %+v, %v", s, err)
	}
}

func TestDelete(t *testing.T) {
	for _, storage := range []config.Storage{config.StorageKeyring, config.StorageFile} {
		m, _, _, cfg := setup(t)
		save(t, m, cfg, storage, url, "secret")
		for _, want := range []bool{true, false} {
			if removed, err := m.Delete(cfg, "work"); err != nil || removed != want {
				t.Errorf("%s: Delete() = %v, %v; want %v", storage, removed, err, want)
			}
		}
		if s, err := m.Resolve(cfg); err == nil {
			t.Errorf("%s: session = %+v after deletion", storage, s)
		}
	}
	m, _, _, cfg := setup(t)
	if _, err := m.Delete(cfg, "missing"); err == nil {
		t.Error("deleting a missing profile succeeded")
	}
}
