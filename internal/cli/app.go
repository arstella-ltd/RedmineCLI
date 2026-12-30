// Package cli は redmine コマンドの引数解析と各コマンドの処理を実装する。
package cli

import (
	"bufio"
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"time"

	"github.com/spf13/cobra"
	"golang.org/x/term"

	"github.com/arstella-ltd/RedmineCLI/internal/auth"
	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/extension"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

// App はコマンドの実行に必要な外部環境。テストでは各フィールドを差し替える。
type App struct {
	In      io.Reader
	Out     io.Writer
	Err     io.Writer
	Getenv  func(string) string
	Environ func() []string
	Keyring auth.Keyring
	Now     func() time.Time
	OpenURL func(string) error

	// Interactive は標準入力が端末のとき true。
	Interactive bool
	// ReadSecret は入力を画面に出さずに 1 行読む。
	ReadSecret func() (string, error)
	// Width は標準出力が端末のときの桁数。端末でなければ 0。
	Width int

	verbose bool
	// apiKey は使用中の API キー。エラーの表示から除くために保持する。
	apiKey string
	lines  *bufio.Reader
}

// NewApp は実際の端末と OS を使う App を作る。
func NewApp() *App {
	stdin, stdout := int(os.Stdin.Fd()), int(os.Stdout.Fd())
	width, _, err := term.GetSize(stdout)
	if err != nil {
		width = 0
	}
	return &App{
		In:          os.Stdin,
		Out:         os.Stdout,
		Err:         os.Stderr,
		Getenv:      os.Getenv,
		Environ:     os.Environ,
		Keyring:     auth.OSKeyring{},
		Now:         time.Now,
		OpenURL:     openURL,
		Interactive: term.IsTerminal(stdin),
		ReadSecret: func() (string, error) {
			b, err := term.ReadPassword(stdin)
			return string(b), err
		},
		Width: width,
	}
}

// exitError は、メッセージを表示済みのまま指定のコードで終了することを表す。
type exitError int

func (e exitError) Error() string { return fmt.Sprintf("exit status %d", int(e)) }

// Run はコマンドを実行し、終了コードを返す。
func (a *App) Run(ctx context.Context, args []string) int {
	root := a.rootCommand()
	err := a.run(ctx, root, args)
	var exit exitError
	if errors.As(err, &exit) {
		return int(exit)
	}
	if err != nil {
		fmt.Fprintln(a.Err, "Error: "+a.errorText(err))
		return 1
	}
	return 0
}

// errorText は表示用のエラー文を返す。サーバーが返した名前なども含むため、
// 制御文字と API キーを除く。
func (a *App) errorText(err error) string {
	return redmine.Redact(output.Text(err.Error()), a.apiKey)
}

func (a *App) run(ctx context.Context, root *cobra.Command, args []string) error {
	if len(args) > 0 && !strings.HasPrefix(args[0], "-") && !isBuiltin(root, args[0]) {
		if path := extension.Find(args[0], extension.SearchDirs(a.Getenv)); path != "" {
			return a.runExtension(path, args[1:])
		}
	}
	root.SetArgs(args)
	return root.ExecuteContext(ctx)
}

func isBuiltin(root *cobra.Command, name string) bool {
	root.InitDefaultHelpCmd()
	root.InitDefaultCompletionCmd(name)
	if strings.HasPrefix(name, "__complete") {
		return true
	}
	for _, cmd := range root.Commands() {
		if cmd.Name() == name || cmd.HasAlias(name) {
			return true
		}
	}
	return false
}

func (a *App) runExtension(path string, args []string) error {
	m, cfg, err := a.load()
	if err != nil {
		return err
	}
	env := append(a.Environ(),
		"REDMINE_CONFIG_DIR="+m.Store.Dir,
		"REDMINE_TIME_FORMAT="+string(cfg.TimeFormat),
		"REDMINE_OUTPUT_FORMAT="+string(cfg.OutputFormat),
	)
	session, err := m.Resolve(cfg)
	if err == nil {
		env = append(env,
			"REDMINE_URL="+session.Profile.URL,
			"REDMINE_API_KEY="+session.APIKey,
			"REDMINE_USER="+session.Profile.UserName,
			"REDMINE_PROJECT="+session.Profile.DefaultProject,
		)
	} else {
		// 認証を使わない拡張機能もあるため、キーなしで実行する。
		fmt.Fprintln(a.Err, "Warning: running the extension without Redmine credentials: "+a.errorText(err))
	}
	code, err := extension.Run(path, args, env, a.In, a.Out, a.Err)
	if err != nil {
		return fmt.Errorf("cannot run %s: %w", path, err)
	}
	if code != 0 {
		return exitError(code)
	}
	return nil
}

func (a *App) load() (auth.Manager, *config.Config, error) {
	dir, err := config.Dir(a.Getenv)
	if err != nil {
		return auth.Manager{}, nil, err
	}
	m := auth.Manager{Store: config.Store{Dir: dir}, Keyring: a.Keyring, Getenv: a.Getenv}
	cfg, err := m.Store.Load()
	return m, cfg, err
}

// conn は認証済みの接続と、出力に使う設定。
type conn struct {
	*redmine.Client
	session *auth.Session
	cfg     *config.Config
}

func (a *App) connect() (*conn, error) {
	m, cfg, err := a.load()
	if err != nil {
		return nil, err
	}
	session, err := m.Resolve(cfg)
	if err != nil {
		return nil, err
	}
	return &conn{a.client(session.Profile.URL, session.APIKey), session, cfg}, nil
}

func (a *App) client(url, key string) *redmine.Client {
	a.apiKey = key
	return redmine.New(url, key, func(format string, args ...any) {
		if a.verbose {
			fmt.Fprintf(a.Err, "[verbose] "+format+"\n", args...)
		}
	})
}

func (c *conn) issueURL(id int) string {
	return fmt.Sprintf("%s/issues/%d", c.session.Profile.URL, id)
}

// baseURL は API キーを読まずに接続先を返す。ブラウザーで開くときに使う。
func (a *App) baseURL() (string, error) {
	m, cfg, err := a.load()
	if err != nil {
		return "", err
	}
	profile, err := m.Target(cfg)
	return profile.URL, err
}

func (a *App) browse(url string) error {
	fmt.Fprintln(a.Err, "Opening "+url)
	if err := a.OpenURL(url); err != nil {
		return fmt.Errorf("cannot open the browser: %w", err)
	}
	return nil
}

func openURL(url string) error {
	name, args := "xdg-open", []string{url}
	switch runtime.GOOS {
	case "windows":
		name, args = "rundll32", []string{"url.dll,FileProtocolHandler", url}
	case "darwin":
		name = "open"
	}
	if browser := os.Getenv("BROWSER"); browser != "" {
		name, args = browser, []string{url}
		if strings.Contains(browser, "%s") {
			fields := strings.Fields(browser)
			for i := range fields {
				fields[i] = strings.ReplaceAll(fields[i], "%s", url)
			}
			name, args = fields[0], fields[1:]
		}
	}
	cmd := exec.Command(name, args...)
	if err := cmd.Start(); err != nil {
		return err
	}
	return cmd.Process.Release()
}

// prompt は対話入力を 1 行読む。
func (a *App) prompt(label string) (string, error) {
	fmt.Fprint(a.Err, label+": ")
	if a.lines == nil {
		a.lines = bufio.NewReader(a.In)
	}
	line, err := a.lines.ReadString('\n')
	if err != nil && (line == "" || !errors.Is(err, io.EOF)) {
		return "", fmt.Errorf("cannot read input: %w", err)
	}
	return strings.TrimSpace(line), nil
}

func (a *App) printf(format string, args ...any) {
	fmt.Fprintf(a.Out, format, args...)
}
