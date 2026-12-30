package sixel

import (
	"bytes"
	"image"
	"image/color"
	"image/png"
	"strings"
	"testing"

	gosixel "github.com/mattn/go-sixel"
)

func TestWriteScalesAndEncodes(t *testing.T) {
	src := image.NewRGBA(image.Rect(0, 0, 400, 120))
	for y := range 120 {
		for x := range 400 {
			src.Set(x, y, color.RGBA{255, 0, 0, 255})
		}
	}
	var data, out bytes.Buffer
	if err := png.Encode(&data, src); err != nil {
		t.Fatal(err)
	}
	if err := Write(&out, &data, 200); err != nil {
		t.Fatal(err)
	}
	if s := out.String(); !strings.HasPrefix(s, "\x1bP") || !strings.HasSuffix(s, "\x1b\\\n") {
		t.Fatalf("not a Sixel sequence: %.20q ... %q", s, s[len(s)-5:])
	}
	var img image.Image
	if err := gosixel.NewDecoder(&out).Decode(&img); err != nil {
		t.Fatal(err)
	}
	if b := img.Bounds(); b.Dx() != 200 || b.Dy() != 60 {
		t.Errorf("size = %v, want 200x60", b)
	}
	if r, g, b, _ := img.At(100, 30).RGBA(); r>>8 < 250 || g>>8 > 5 || b>>8 > 5 {
		t.Errorf("color = %d,%d,%d, want red", r>>8, g>>8, b>>8)
	}
}

func TestWriteRejectsInvalidImage(t *testing.T) {
	var out bytes.Buffer
	if err := Write(&out, strings.NewReader("not an image"), 200); err == nil || out.Len() != 0 {
		t.Errorf("error = %v, output = %q", err, out.String())
	}
}
