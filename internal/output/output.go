// Package output は端末向けの表と時刻、JSON の出力を扱う。
package output

import (
	"encoding/json"
	"fmt"
	"io"
	"strings"
	"time"
	"unicode"

	"github.com/mattn/go-runewidth"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
)

const (
	columnGap      = "  "
	minColumnWidth = 10
)

// JSON は値を整形した JSON で書く。
func JSON(w io.Writer, value any) error {
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	return enc.Encode(value)
}

// Table は列をそろえた表。
type Table struct {
	Header []string
	Rows   [][]string
}

// Render は表を書く。width が正なら、その桁数に収まるよう幅の広い列から縮める。
// パイプやファイルへの出力では 0 を渡し、値を切り詰めない。
func (t Table) Render(w io.Writer, width int) error {
	rows := make([][]string, 0, len(t.Rows)+1)
	rows = append(rows, t.Header)
	widths := make([]int, len(t.Header))
	for i, h := range t.Header {
		widths[i] = runewidth.StringWidth(h)
	}
	for _, row := range t.Rows {
		cells := make([]string, len(t.Header))
		for i := range cells {
			cells[i] = Line(row[i])
			widths[i] = max(widths[i], runewidth.StringWidth(cells[i]))
		}
		rows = append(rows, cells)
	}
	if width > 0 {
		shrink(widths, width-len(columnGap)*(len(widths)-1))
	}
	var b strings.Builder
	for _, row := range rows {
		var line strings.Builder
		for i, cell := range row {
			if i > 0 {
				line.WriteString(columnGap)
			}
			line.WriteString(runewidth.FillRight(runewidth.Truncate(cell, widths[i], "…"), widths[i]))
		}
		b.WriteString(strings.TrimRight(line.String(), " "))
		b.WriteByte('\n')
	}
	_, err := io.WriteString(w, b.String())
	return err
}

// shrink は合計が limit に収まるまで、最も広い列を 1 桁ずつ縮める。
func shrink(widths []int, limit int) {
	total := 0
	for _, w := range widths {
		total += w
	}
	for ; total > limit; total-- {
		widest := 0
		for i, w := range widths {
			if w > widths[widest] {
				widest = i
			}
		}
		if widths[widest] <= minColumnWidth {
			return
		}
		widths[widest]--
	}
}

// Line はサーバーから受け取った文字列を 1 行にし、制御文字を除く。
func Line(s string) string {
	return Text(strings.Join(strings.FieldsFunc(s, func(r rune) bool {
		return r == '\n' || r == '\r' || r == '\t'
	}), " "))
}

// Text は改行とタブ以外の制御文字を除く。チケットの本文に含まれる
// エスケープシーケンスで端末を操作されないようにするため。
func Text(s string) string {
	return strings.Map(func(r rune) rune {
		if r != '\n' && r != '\t' && unicode.IsControl(r) {
			return -1
		}
		return r
	}, s)
}

// Time は指定した形式で時刻を返す。
func Time(t, now time.Time, format config.TimeFormat) string {
	if t.IsZero() {
		return ""
	}
	switch format {
	case config.TimeAbsolute:
		return t.Local().Format("2006-01-02 15:04")
	case config.TimeUTC:
		return t.UTC().Format("2006-01-02 15:04:05 UTC")
	}
	d := now.Sub(t)
	const day = 24 * time.Hour
	switch {
	case d < time.Minute:
		return "less than a minute ago"
	case d < time.Hour:
		return ago(int(d/time.Minute), "minute")
	case d < day:
		return ago(int(d/time.Hour), "hour")
	case d < 30*day:
		return ago(int(d/day), "day")
	case d < 365*day:
		return ago(int(d/(30*day)), "month")
	}
	return ago(int(d/(365*day)), "year")
}

func ago(n int, unit string) string {
	if n != 1 {
		unit += "s"
	}
	return fmt.Sprintf("about %d %s ago", n, unit)
}

// Size はバイト数を読みやすい単位で返す。
func Size(bytes int64) string {
	units := []string{"B", "KB", "MB", "GB", "TB"}
	size, i := float64(bytes), 0
	for size >= 1024 && i < len(units)-1 {
		size /= 1024
		i++
	}
	if i == 0 {
		return fmt.Sprintf("%d B", bytes)
	}
	return fmt.Sprintf("%.1f %s", size, units[i])
}
