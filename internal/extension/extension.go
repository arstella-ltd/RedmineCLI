// Package extension は redmine-<name> という名前の外部コマンドを探して実行する。
package extension

import (
	"errors"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
)

// パス区切りを含む名前で、検索先の外にあるファイルを実行させない。
var validName = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9_-]*$`)

// SearchDirs は拡張機能を探すディレクトリを優先順に返す。
func SearchDirs(getenv func(string) string) []string {
	var dirs []string
	if runtime.GOOS == "windows" {
		if base := getenv("LOCALAPPDATA"); base != "" {
			dirs = append(dirs, filepath.Join(base, "redmine", "extensions"))
		}
	} else if home := getenv("HOME"); home != "" {
		dirs = append(dirs, filepath.Join(home, ".local", "share", "redmine", "extensions"))
	}
	if exe, err := os.Executable(); err == nil {
		dirs = append(dirs, filepath.Dir(exe))
	}
	for _, dir := range filepath.SplitList(getenv("PATH")) {
		// 相対パスは、作業ディレクトリに置かれたファイルを実行しうるため除く。
		if filepath.IsAbs(dir) {
			dirs = append(dirs, dir)
		}
	}
	return dirs
}

// Find は拡張機能の実行ファイルを返す。見つからなければ空文字列を返す。
func Find(name string, dirs []string) string {
	if !validName.MatchString(name) {
		return ""
	}
	suffixes := []string{"", ".sh"}
	if runtime.GOOS == "windows" {
		suffixes = []string{".exe", ".cmd", ".bat"}
	}
	for _, dir := range dirs {
		for _, suffix := range suffixes {
			path := filepath.Join(dir, "redmine-"+name+suffix)
			info, err := os.Stat(path)
			if err != nil || !info.Mode().IsRegular() {
				continue
			}
			if runtime.GOOS == "windows" || info.Mode()&0o111 != 0 {
				return path
			}
		}
	}
	return ""
}

// Run は拡張機能を実行し、終了コードを返す。
func Run(path string, args, env []string, in io.Reader, out, errOut io.Writer) (int, error) {
	cmd, err := command(path, args)
	if err != nil {
		return 1, err
	}
	cmd.Env = env
	cmd.Stdin, cmd.Stdout, cmd.Stderr = in, out, errOut
	err = cmd.Run()
	var exitErr *exec.ExitError
	if errors.As(err, &exitErr) && exitErr.ExitCode() >= 0 {
		return exitErr.ExitCode(), nil
	}
	if err != nil {
		return 1, err
	}
	return 0, nil
}
