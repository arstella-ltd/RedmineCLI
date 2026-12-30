//! 画像を Sixel の制御文字列へ変換する。

use std::collections::BTreeMap;
use std::fmt::Write;

use color_quant::NeuQuant;
use image::{ImageError, RgbaImage, imageops::FilterType};

const MAX_COLORS: usize = 256;
/// Sixel の 1 文字は縦 6 ピクセルを表す。
const BAND_HEIGHT: u32 = 6;
const OPAQUE: u8 = 128;

pub fn render(bytes: &[u8], max_width: u32) -> Result<String, ImageError> {
    let mut picture = image::load_from_memory(bytes)?;
    if picture.width() > max_width {
        picture = picture.resize(max_width, u32::MAX, FilterType::Triangle);
    }
    Ok(encode(&picture.into_rgba8()))
}

fn encode(picture: &RgbaImage) -> String {
    let (width, height) = picture.dimensions();
    let (palette, pixels) = quantize(picture);

    // 2 番目の引数 1 は、描かないピクセルに端末の背景を残す指定。
    let mut out = format!("\x1bP0;1;0q\"1;1;{width};{height}");
    for (index, [r, g, b]) in palette.iter().enumerate() {
        let percent = |value: u8| u32::from(value) * 100 / 255;
        write_to(
            &mut out,
            format_args!("#{index};2;{};{};{}", percent(*r), percent(*g), percent(*b)),
        );
    }
    let band = (width * BAND_HEIGHT) as usize;
    for (index, rows) in pixels.chunks(band).enumerate() {
        if index > 0 {
            out.push('-');
        }
        encode_band(&mut out, rows, width as usize);
    }
    out.push_str("\x1b\\");
    out
}

fn encode_band(out: &mut String, rows: &[Option<u8>], width: usize) {
    let mut layers: BTreeMap<u8, Vec<u8>> = BTreeMap::new();
    for (position, color) in rows.iter().enumerate() {
        if let Some(color) = color {
            let layer = layers.entry(*color).or_insert_with(|| vec![0; width]);
            layer[position % width] |= 1 << (position / width);
        }
    }
    for (index, (color, layer)) in layers.iter().enumerate() {
        if index > 0 {
            out.push('$');
        }
        write_to(out, format_args!("#{color}"));
        for run in layer.chunk_by(|a, b| a == b) {
            let symbol = char::from(b'?' + run[0]);
            if run.len() > 3 {
                write_to(out, format_args!("!{}{symbol}", run.len()));
            } else {
                out.extend(run.iter().map(|_| symbol));
            }
        }
    }
}

/// 最大 256 色のパレットと、各ピクセルのパレット番号を返す。透明なピクセルは `None`。
fn quantize(picture: &RgbaImage) -> (Vec<[u8; 3]>, Vec<Option<u8>>) {
    let mut exact: BTreeMap<[u8; 3], u8> = BTreeMap::new();
    for pixel in picture.pixels().filter(|pixel| pixel[3] >= OPAQUE) {
        let color = [pixel[0], pixel[1], pixel[2]];
        if exact.contains_key(&color) {
            continue;
        }
        let Ok(index) = u8::try_from(exact.len()) else {
            return approximate(picture);
        };
        exact.insert(color, index);
    }
    let mut palette = vec![[0; 3]; exact.len()];
    for (color, index) in &exact {
        palette[usize::from(*index)] = *color;
    }
    let pixels = picture
        .pixels()
        .map(|pixel| (pixel[3] >= OPAQUE).then(|| exact[&[pixel[0], pixel[1], pixel[2]]]))
        .collect();
    (palette, pixels)
}

fn approximate(picture: &RgbaImage) -> (Vec<[u8; 3]>, Vec<Option<u8>>) {
    // 1 が最高品質で 30 が最速。10 は color_quant が勧める中間の値。
    let network = NeuQuant::new(10, MAX_COLORS, picture.as_raw());
    let palette = network.color_map_rgb().as_chunks::<3>().0.to_vec();
    let pixels = picture
        .pixels()
        .map(|pixel| (pixel[3] >= OPAQUE).then(|| network.index_of(&pixel.0) as u8))
        .collect();
    (palette, pixels)
}

fn write_to(out: &mut String, text: std::fmt::Arguments) {
    out.write_fmt(text)
        .expect("writing to a String never fails");
}

#[cfg(test)]
mod tests {
    use image::Rgba;

    use super::*;

    #[test]
    fn encodes_runs_bands_and_transparency() {
        let mut picture = RgbaImage::from_pixel(5, 7, Rgba([255, 0, 0, 255]));
        picture.put_pixel(4, 6, Rgba([0, 0, 0, 0]));
        assert_eq!(
            encode(&picture),
            "\x1bP0;1;0q\"1;1;5;7#0;2;100;0;0#0!5~-#0!4@?\x1b\\"
        );
    }

    #[test]
    fn many_colors_are_reduced_to_the_palette_limit() {
        let picture =
            RgbaImage::from_fn(32, 32, |x, y| Rgba([(x * 8) as u8, (y * 8) as u8, 99, 255]));
        let (palette, pixels) = quantize(&picture);
        assert_eq!(palette.len(), MAX_COLORS);
        assert!(pixels.iter().all(Option::is_some));
    }
}
