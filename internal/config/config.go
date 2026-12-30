// Package config は設定ファイル (config.yml) と平文の資格情報ファイル
// (credentials.yml) を読み書きする。
package config

import (
	"errors"
	"fmt"
	"io/fs"
	"maps"
	"net"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strings"

	"github.com/goccy/go-yaml"
)

const (
	configFile      = "config.yml"
	credentialsFile = "credentials.yml"

	// DefaultProfile はプロファイル名を省略したときの名前。
	DefaultProfile = "default"
	// DefaultPageSize は一覧コマンドの既定の件数。
	DefaultPageSize = 30
)

// Storage は API キーの保存先。
type Storage string

const (
	StorageKeyring Storage = "keyring"
	StorageFile    Storage = "file"
)

// TimeFormat は日時の表示形式。
type TimeFormat string

const (
	TimeRelative TimeFormat = "relative"
	TimeAbsolute TimeFormat = "absolute"
	TimeUTC      TimeFormat = "utc"
)

// OutputFormat は一覧と詳細の既定の出力形式。
type OutputFormat string

const (
	OutputTable OutputFormat = "table"
	OutputJSON  OutputFormat = "json"
)

// Profile は 1 つの Redmine サーバーへの接続設定。API キーは含めない。
type Profile struct {
	URL            string  `yaml:"url"`
	AuthStorage    Storage `yaml:"auth_storage"`
	UserName       string  `yaml:"user_name,omitempty"`
	DefaultProject string  `yaml:"default_project,omitempty"`
}

// Config は config.yml の内容。秘密情報を持つフィールドを追加しない。
type Config struct {
	CurrentProfile string             `yaml:"current_profile"`
	Profiles       map[string]Profile `yaml:"profiles,omitempty"`
	TimeFormat     TimeFormat         `yaml:"time_format"`
	OutputFormat   OutputFormat       `yaml:"output_format"`
	PageSize       int                `yaml:"page_size"`
}

// credentials は credentials.yml の内容。C#、Rust、Blood 版と同じ形式で、
// Profiles は Account の値で引く。
type credentials struct {
	Profiles map[string]credential `yaml:"profiles"`
}

type credential struct {
	APIKey string `yaml:"api_key"`
}

// Account は API キーを引く名前を返す。config.yml だけが古いまま残っても、
// 別の接続先へキーを送らないよう、キーを検証した接続先を含める。
func Account(normalizedURL, profile string) string {
	return normalizedURL + "|" + profile
}

// accountProfile は Account の値からプロファイル名を返す。正規化した URL は
// "|" を含まない。"|" がない項目は、プロファイル名だけで引く以前の形式。
func accountProfile(account string) string {
	if _, profile, ok := strings.Cut(account, "|"); ok {
		return profile
	}
	return account
}

// Store は設定ディレクトリ内のファイルを扱う。
type Store struct {
	Dir string
}

// Dir は設定ディレクトリのパスを返す。
func Dir(getenv func(string) string) (string, error) {
	if dir := getenv("REDMINE_CONFIG_DIR"); dir != "" {
		return filepath.Abs(dir)
	}
	if runtime.GOOS == "windows" {
		appData := getenv("APPDATA")
		if appData == "" {
			return "", errors.New("APPDATA is not set; set REDMINE_CONFIG_DIR")
		}
		return filepath.Join(appData, "redmine"), nil
	}
	home := getenv("HOME")
	if home == "" {
		return "", errors.New("HOME is not set; set REDMINE_CONFIG_DIR")
	}
	return filepath.Join(home, ".config", "redmine"), nil
}

// Load は config.yml を読む。ファイルがなければ既定値を返す。
func (s Store) Load() (*Config, error) {
	cfg := &Config{}
	path := filepath.Join(s.Dir, configFile)
	data, err := readOptional(path)
	if err != nil {
		return nil, err
	}

	// C# 版の config.yml は API キーを含む別形式。読み替えると次の保存で
	// 元のキーを失うため、ここで止める。
	var legacy struct {
		CurrentProfile *string `yaml:"currentProfile"`
	}
	if err := yaml.Unmarshal(data, &legacy); err != nil {
		return nil, parseError(path)
	}
	if legacy.CurrentProfile != nil {
		return nil, fmt.Errorf("%s was written by the earlier .NET version and cannot be read. Move or delete it, then run 'redmine auth login'", path)
	}

	if err := yaml.Unmarshal(data, cfg); err != nil {
		return nil, parseError(path)
	}
	if cfg.CurrentProfile == "" {
		cfg.CurrentProfile = DefaultProfile
	}
	if cfg.Profiles == nil {
		cfg.Profiles = map[string]Profile{}
	}
	if cfg.TimeFormat == "" {
		cfg.TimeFormat = TimeRelative
	}
	if cfg.OutputFormat == "" {
		cfg.OutputFormat = OutputTable
	}
	if cfg.PageSize <= 0 {
		cfg.PageSize = DefaultPageSize
	}
	for name, p := range cfg.Profiles {
		// 手で編集した URL も、保存済みのキーを引ける形にそろえる。
		if normalized, err := NormalizeURL(p.URL); err == nil {
			p.URL = normalized
			cfg.Profiles[name] = p
		}
		switch p.AuthStorage {
		case "":
			p.AuthStorage = StorageKeyring
			cfg.Profiles[name] = p
		case StorageKeyring, StorageFile:
		default:
			return nil, fmt.Errorf("%s: profile %q has an invalid auth_storage %q (use keyring or file)", path, name, p.AuthStorage)
		}
	}
	return cfg, nil
}

// Save は config.yml を書く。
func (s Store) Save(cfg *Config) error {
	return s.write(configFile, cfg)
}

// Credential は account の API キーを credentials.yml から返す。なければ空文字列を返す。
func (s Store) Credential(account string) (string, error) {
	creds, err := s.loadCredentials()
	if err != nil {
		return "", err
	}
	return creds.Profiles[account].APIKey, nil
}

// SetCredential は account の API キーを credentials.yml に平文で保存する。
func (s Store) SetCredential(account, key string) error {
	creds, err := s.loadCredentials()
	if err != nil {
		return err
	}
	creds.Profiles[account] = credential{APIKey: key}
	return s.write(credentialsFile, creds)
}

// DeleteCredential は account の API キーを credentials.yml から消す。消したときに true を返す。
func (s Store) DeleteCredential(account string) (bool, error) {
	return s.deleteCredentials(func(a string) bool { return a == account })
}

// DeleteProfileCredentials は、接続先を問わず profile の API キーを
// credentials.yml から消す。keep の項目は残す。消したときに true を返す。
func (s Store) DeleteProfileCredentials(profile, keep string) (bool, error) {
	return s.deleteCredentials(func(a string) bool { return a != keep && accountProfile(a) == profile })
}

func (s Store) deleteCredentials(match func(account string) bool) (bool, error) {
	creds, err := s.loadCredentials()
	if err != nil {
		return false, err
	}
	before := len(creds.Profiles)
	maps.DeleteFunc(creds.Profiles, func(account string, _ credential) bool { return match(account) })
	if len(creds.Profiles) == before {
		return false, nil
	}
	if len(creds.Profiles) == 0 {
		return true, os.Remove(filepath.Join(s.Dir, credentialsFile))
	}
	return true, s.write(credentialsFile, creds)
}

func (s Store) loadCredentials() (*credentials, error) {
	path := filepath.Join(s.Dir, credentialsFile)
	data, err := readOptional(path)
	if err != nil {
		return nil, err
	}
	creds := &credentials{}
	if err := yaml.Unmarshal(data, creds); err != nil {
		return nil, parseError(path)
	}
	if creds.Profiles == nil {
		creds.Profiles = map[string]credential{}
	}
	return creds, nil
}

// write は本人だけが読める一時ファイルに書いてから置き換える。
func (s Store) write(name string, value any) (err error) {
	data, err := yaml.Marshal(value)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(s.Dir, 0o700); err != nil {
		return err
	}
	tmp, err := os.CreateTemp(s.Dir, name+".*.tmp")
	if err != nil {
		return err
	}
	defer func() {
		if err != nil {
			tmp.Close()
			os.Remove(tmp.Name())
		}
	}()
	if err = restrictToOwner(tmp.Name()); err != nil {
		return fmt.Errorf("cannot restrict access to %s: %w", tmp.Name(), err)
	}
	if _, err = tmp.Write(data); err != nil {
		return err
	}
	if err = tmp.Close(); err != nil {
		return err
	}
	return os.Rename(tmp.Name(), filepath.Join(s.Dir, name))
}

func readOptional(path string) ([]byte, error) {
	data, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return nil, nil
	}
	return data, err
}

// parseError は YAML の構文エラーを返す。goccy/go-yaml のエラーは該当行の
// 内容を含み、資格情報が出力されうるため、元のエラーは包まない。
func parseError(path string) error {
	return fmt.Errorf("cannot parse %s: invalid YAML", path)
}

// NormalizeURL は Redmine のベース URL を検証し、表記の揺れをなくす。
// サブパスは保持する。
func NormalizeURL(raw string) (string, error) {
	u, err := url.Parse(strings.TrimSpace(raw))
	if err != nil {
		return "", errors.New("invalid URL")
	}
	u.Scheme = strings.ToLower(u.Scheme)
	if (u.Scheme != "http" && u.Scheme != "https") || u.Hostname() == "" {
		return "", errors.New("invalid URL: use the form https://redmine.example.com")
	}
	if u.User != nil {
		return "", errors.New("invalid URL: do not include a user name or password")
	}
	host, port := strings.ToLower(u.Hostname()), u.Port()
	if (u.Scheme == "http" && port == "80") || (u.Scheme == "https" && port == "443") {
		port = ""
	}
	switch {
	case port != "":
		host = net.JoinHostPort(host, port)
	case strings.Contains(host, ":"):
		host = "[" + host + "]"
	}
	return u.Scheme + "://" + host + strings.TrimRight(u.EscapedPath(), "/"), nil
}
