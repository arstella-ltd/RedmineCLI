// Package sixel は画像を Sixel 形式で書く。
package sixel

import (
	"bytes"
	"errors"
	"fmt"
	"image"
	_ "image/gif"  // 画像形式の登録
	_ "image/jpeg" // 画像形式の登録
	_ "image/png"  // 画像形式の登録
	"io"

	gosixel "github.com/mattn/go-sixel"
	_ "golang.org/x/image/bmp" // 画像形式の登録
	"golang.org/x/image/draw"
	_ "golang.org/x/image/webp" // 画像形式の登録
)

const (
	maxBytes  = 50 << 20
	maxPixels = 50_000_000
)

// Write は画像を読み、幅が maxWidth を超えるときは縮小して書く。
func Write(w io.Writer, r io.Reader, maxWidth int) error {
	data, err := io.ReadAll(io.LimitReader(r, maxBytes+1))
	if err != nil {
		return err
	}
	if len(data) > maxBytes {
		return errors.New("the image file is too large to display")
	}
	// 展開後に巨大になる画像を、デコードする前に拒む。
	cfg, _, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil {
		return fmt.Errorf("cannot decode the image: %w", err)
	}
	if int64(cfg.Width)*int64(cfg.Height) > maxPixels {
		return errors.New("the image has too many pixels to display")
	}
	img, _, err := image.Decode(bytes.NewReader(data))
	if err != nil {
		return fmt.Errorf("cannot decode the image: %w", err)
	}
	if b := img.Bounds(); b.Dx() > maxWidth {
		scaled := image.NewRGBA(image.Rect(0, 0, maxWidth, max(1, b.Dy()*maxWidth/b.Dx())))
		draw.ApproxBiLinear.Scale(scaled, scaled.Bounds(), img, b, draw.Src, nil)
		img = scaled
	}
	if err := gosixel.NewEncoder(w).Encode(img); err != nil {
		return err
	}
	_, err = io.WriteString(w, "\n")
	return err
}
