// Package redminecli は --license で表示するライセンス文書を埋め込む。
package redminecli

import _ "embed"

//go:embed LICENSE
var License string

//go:embed THIRD-PARTY-NOTICES.txt
var ThirdPartyNotices string
