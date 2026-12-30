package extension

import (
	"errors"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"

	"golang.org/x/sys/windows"
)

func command(path string, args []string) (*exec.Cmd, error) {
	if ext := strings.ToLower(filepath.Ext(path)); ext != ".cmd" && ext != ".bat" {
		return exec.Command(path, args...), nil
	}
	system, err := windows.GetSystemDirectory()
	if err != nil {
		return nil, err
	}
	line, err := batchCommandLine(path, args)
	if err != nil {
		return nil, err
	}
	cmd := exec.Command(filepath.Join(system, "cmd.exe"))
	cmd.SysProcAttr = &syscall.SysProcAttr{CmdLine: line}
	return cmd, nil
}

// batchCommandLine は cmd.exe に渡すコマンドラインを作る。os/exec の引用は
// cmd.exe の規則と異なり、& や % を含む引数が別のコマンドや環境変数として
// 解釈されるため、Rust 標準ライブラリと同じ規則で引用する。奇数個の " を
// 含む引数は、バッチファイルが呼ぶプログラムによって区切りの解釈が異なる。
func batchCommandLine(path string, args []string) (string, error) {
	var b strings.Builder
	b.WriteString(`cmd.exe /e:ON /v:OFF /d /c "`)
	b.WriteString(`"` + strings.ReplaceAll(path, "%", "%%cd:~,%") + `"`)
	for _, arg := range args {
		if strings.ContainsAny(arg, "\r\n\x00") {
			return "", errors.New("arguments for .cmd and .bat extensions cannot contain line breaks")
		}
		b.WriteString(` "`)
		backslashes := 0
		for _, r := range arg {
			switch r {
			case '\\':
				backslashes++
			case '"':
				b.WriteString(strings.Repeat(`\`, backslashes) + `"`)
				backslashes = 0
			case '%':
				b.WriteString("%%cd:~,")
				backslashes = 0
			default:
				backslashes = 0
			}
			b.WriteRune(r)
		}
		b.WriteString(strings.Repeat(`\`, backslashes) + `"`)
	}
	b.WriteString(`"`)
	return b.String(), nil
}
