package redmine

import (
	"net/url"
	"strings"
)

const redacted = "[REDACTED]"

// Redact は text に含まれる API キーを、URL 用に符号化した形も含めて伏せる。
func Redact(text, key string) string {
	if key == "" {
		return text
	}
	return strings.NewReplacer(
		key, redacted,
		url.QueryEscape(key), redacted,
		url.PathEscape(key), redacted,
	).Replace(text)
}

// redactedError は、元のエラーの種類を保ったまま、表示する文の API キーを伏せる。
type redactedError struct {
	err error
	key string
}

func (e *redactedError) Error() string { return Redact(e.err.Error(), e.key) }
func (e *redactedError) Unwrap() error { return e.err }

// redact は、サーバーの応答や転送先を含みうるエラーに使う。
func (c *Client) redact(err error) error {
	return &redactedError{err, c.key}
}
