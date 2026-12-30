package cli

import "golang.org/x/sys/windows"

// enableTerminalSequences は、コンソールが Sixel を含む制御シーケンスを
// 解釈するようにする。出力先がコンソールでなければ何もしない。
func enableTerminalSequences() {
	var mode uint32
	if windows.GetConsoleMode(windows.Stdout, &mode) == nil {
		_ = windows.SetConsoleMode(windows.Stdout, mode|windows.ENABLE_VIRTUAL_TERMINAL_PROCESSING)
	}
}
