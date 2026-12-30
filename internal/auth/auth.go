// Package auth は API キーの保存先と解決順序を扱う。
package auth

import (
	"errors"
	"fmt"

	"github.com/zalando/go-keyring"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
)

const service = "redmine-cli"

// ErrNotFound はキーリングに該当する項目がないことを表す。
var ErrNotFound = errors.New("API key not found in the OS keyring")

// Keyring は OS のキーリングのうち、この CLI が使う操作。
type Keyring interface {
	Get(service, account string) (string, error)
	Set(service, account, secret string) error
	Delete(service, account string) error
}

// OSKeyring は実行中の OS のキーリングを使う。
type OSKeyring struct{}

func (OSKeyring) Get(service, account string) (string, error) {
	secret, err := keyring.Get(service, account)
	return secret, translate(err)
}

func (OSKeyring) Set(service, account, secret string) error {
	return translate(keyring.Set(service, account, secret))
}

func (OSKeyring) Delete(service, account string) error {
	return translate(keyring.Delete(service, account))
}

func translate(err error) error {
	if errors.Is(err, keyring.ErrNotFound) {
		return ErrNotFound
	}
	return err
}

// Source は API キーの取得元。
type Source string

const (
	SourceEnv     Source = "env"
	SourceKeyring Source = "keyring"
	SourceFile    Source = "file"
)

// Session は 1 回の実行で使う接続先と API キー。
type Session struct {
	ProfileName string
	Profile     config.Profile
	APIKey      string
	Source      Source
}

// NotLoggedInError は API キーまたは接続先がないことを表す。
type NotLoggedInError struct{ Reason string }

func (e *NotLoggedInError) Error() string {
	return e.Reason + ". Run 'redmine auth login' or set REDMINE_API_KEY"
}

// Manager は設定、キーリング、環境変数から資格情報を扱う。
type Manager struct {
	Store   config.Store
	Keyring Keyring
	Getenv  func(string) string
}

// Target は接続先を決める。REDMINE_URL は REDMINE_API_KEY と一緒に指定された
// ときだけ使う。保存済みのキーを、環境変数で指定した別のホストへ送らないため。
func (m Manager) Target(cfg *config.Config) (config.Profile, error) {
	profile, ok := cfg.Profiles[cfg.CurrentProfile]
	if raw := m.Getenv("REDMINE_URL"); raw != "" && m.Getenv("REDMINE_API_KEY") != "" {
		url, err := config.NormalizeURL(raw)
		if err != nil {
			return config.Profile{}, fmt.Errorf("REDMINE_URL: %w", err)
		}
		if url != profile.URL {
			return config.Profile{URL: url}, nil
		}
	}
	if !ok || profile.URL == "" {
		return config.Profile{}, &NotLoggedInError{fmt.Sprintf("No Redmine server is configured for profile %q", cfg.CurrentProfile)}
	}
	return profile, nil
}

// Resolve は環境変数、プロファイルの保存先の順に API キーを決める。
// キーリングが使えないときに平文ファイルへは切り替えない。
func (m Manager) Resolve(cfg *config.Config) (*Session, error) {
	profile, err := m.Target(cfg)
	if err != nil {
		return nil, err
	}
	s := &Session{ProfileName: cfg.CurrentProfile, Profile: profile}
	if key := m.Getenv("REDMINE_API_KEY"); key != "" {
		s.APIKey, s.Source = key, SourceEnv
		return s, nil
	}
	switch profile.AuthStorage {
	case config.StorageFile:
		s.Source = SourceFile
		s.APIKey, err = m.Store.Credential(config.Account(profile.URL, s.ProfileName))
	default:
		s.Source = SourceKeyring
		s.APIKey, err = m.Keyring.Get(service, config.Account(profile.URL, s.ProfileName))
		if errors.Is(err, ErrNotFound) {
			err = nil
		} else if err != nil {
			err = fmt.Errorf("cannot read the API key from the OS keyring: %w. Unlock the keyring, set REDMINE_API_KEY, or run 'redmine auth login --insecure-storage'", err)
		}
	}
	if err != nil {
		return nil, err
	}
	if s.APIKey == "" {
		return nil, &NotLoggedInError{fmt.Sprintf("No API key is stored for profile %q at %s", s.ProfileName, profile.URL)}
	}
	return s, nil
}

// Save は検証済みの API キーとプロファイルを保存し、そのプロファイルを選択する。
// 前の保存先に残るキーは、新しい設定を保存した後に消す。設定を保存できない
// ときは、平文のキーを元に戻す。
func (m Manager) Save(cfg *config.Config, name string, profile config.Profile, key string) error {
	old, hadOld := cfg.Profiles[name]
	account := config.Account(profile.URL, name)

	var previous string
	if profile.AuthStorage == config.StorageFile {
		var err error
		if previous, err = m.Store.Credential(account); err != nil {
			return err
		}
		if err := m.Store.SetCredential(account, key); err != nil {
			return fmt.Errorf("cannot save the API key: %w", err)
		}
	} else if err := m.Keyring.Set(service, account, key); err != nil {
		return fmt.Errorf("cannot save the API key to the OS keyring: %w. To store it in plain text instead, use --insecure-storage", err)
	}

	cfg.Profiles[name] = profile
	cfg.CurrentProfile = name
	if err := m.Store.Save(cfg); err != nil {
		err = fmt.Errorf("cannot save the configuration: %w", err)
		if profile.AuthStorage == config.StorageFile {
			if undoErr := m.restoreCredential(account, previous); undoErr != nil {
				return fmt.Errorf("%w. The new API key remains in credentials.yml: %w", err, undoErr)
			}
		}
		return err
	}

	keep := ""
	if profile.AuthStorage == config.StorageFile {
		keep = account
	}
	if _, err := m.Store.DeleteProfileCredentials(name, keep); err != nil {
		return fmt.Errorf("logged in, but the previous API key in credentials.yml was not removed: %w", err)
	}
	if hadOld && old.AuthStorage == config.StorageKeyring &&
		(profile.AuthStorage != config.StorageKeyring || old.URL != profile.URL) {
		err := m.Keyring.Delete(service, config.Account(old.URL, name))
		if err != nil && !errors.Is(err, ErrNotFound) {
			return fmt.Errorf("logged in, but the previous API key was not removed from the OS keyring: %w", err)
		}
	}
	return nil
}

func (m Manager) restoreCredential(account, previous string) error {
	if previous == "" {
		_, err := m.Store.DeleteCredential(account)
		return err
	}
	return m.Store.SetCredential(account, previous)
}

// Delete は保存済みの API キーを消す。消したものがあるときに true を返す。
func (m Manager) Delete(cfg *config.Config, name string) (bool, error) {
	profile, ok := cfg.Profiles[name]
	if !ok {
		return false, fmt.Errorf("profile %q does not exist", name)
	}
	removed, err := m.Store.DeleteProfileCredentials(name, "")
	if err != nil {
		return removed, err
	}
	if profile.AuthStorage == config.StorageFile {
		return removed, nil
	}
	err = m.Keyring.Delete(service, config.Account(profile.URL, name))
	if errors.Is(err, ErrNotFound) {
		return removed, nil
	}
	if err != nil {
		return removed, fmt.Errorf("cannot remove the API key from the OS keyring: %w", err)
	}
	return true, nil
}
