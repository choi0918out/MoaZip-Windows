//! Decode a selected source in the worker. The caller holds the file open,
//! checks the exact image boundary and copies the original bytes unchanged.
use super::{BUFFER, OpenOptions, OpenOptionsExt, Path, Result};
use std::io::{BufRead, BufReader, Seek, Write};
use zune_jpeg::{JpegDecoder, zune_core::options::DecoderOptions};

const LIMIT: usize = 256 << 20;
const LARGE: &str = "이미지를 펼친 크기가 너무 큽니다. 더 작은 이미지를 선택해 주세요.";

fn size(width: usize, height: usize, bytes: Option<usize>) -> Result<usize> {
    if width == 0 || height == 0 || width > (64 << 20) / height {
        return Err(LARGE.into());
    }
    bytes
        .filter(|b| (1..=LIMIT).contains(b))
        .ok_or(LARGE.into())
}

// Only read the orientation SHORT from the first TIFF directory. Ignore
// malformed metadata without ever following links to other directories.
fn orientation(data: &[u8]) -> Option<u16> {
    let data = data.strip_prefix(b"Exif\0\0").unwrap_or(data);
    let (short, long): (fn([u8; 2]) -> u16, fn([u8; 4]) -> u32) = match data.get(..4)? {
        b"II*\0" => (u16::from_le_bytes, u32::from_le_bytes),
        b"MM\0*" => (u16::from_be_bytes, u32::from_be_bytes),
        _ => return None,
    };
    let offset = long(data.get(4..8)?.try_into().ok()?) as usize;
    let entries = data.get(offset..)?;
    let count = short(entries.get(..2)?.try_into().ok()?) as usize;
    for tag in entries[2..].chunks_exact(12).take(count) {
        if short([tag[0], tag[1]]) == 0x112
            && short([tag[2], tag[3]]) == 3
            && long(tag[4..8].try_into().ok()?) == 1
        {
            return Some(short([tag[8], tag[9]]));
        }
    }
    None
}

// Return only a bounded, straight-alpha BGRA bitmap through the worker pipe.
// The source is 8-bit gray, gray/alpha, RGB or RGBA. Average in premultiplied
// colors so fully transparent pixels never tint a neighboring opaque pixel.
fn thumbnail(
    out: &mut dyn Write,
    pixels: &[u8],
    w: usize,
    h: usize,
    exif: Option<&[u8]>,
) -> Result<()> {
    let channels = pixels.len() / (w * h);
    if !(1..=4).contains(&channels) || pixels.len() != channels * w * h {
        return Err("이미지 채널 수가 올바르지 않습니다.".into());
    }
    let direction = exif.and_then(orientation).unwrap_or(1);
    let edge = w.max(h).max(512);
    let scale = |n: usize| ((n * 512 + edge / 2) / edge).max(1);
    let (tw, th) = (scale(w), scale(h));
    let (width, height) = if matches!(direction, 5..=8) {
        (th, tw)
    } else {
        (tw, th)
    };
    let mut bgra = vec![0; width * height * 4];
    for y in 0..th {
        let (top, bottom) = (y * h / th, (y + 1) * h / th);
        for x in 0..tw {
            let (left, right) = (x * w / tw, (x + 1) * w / tw);
            let (mut r, mut g, mut b, mut a) = (0u64, 0u64, 0u64, 0u64);
            for row in top..bottom {
                let line = &pixels[(row * w + left) * channels..(row * w + right) * channels];
                for p in line.chunks_exact(channels) {
                    let (red, green, blue, opacity) = match *p {
                        [v] => (v, v, v, 255),
                        [v, a] => (v, v, v, a),
                        [r, g, b] => (r, g, b, 255),
                        [r, g, b, a] => (r, g, b, a),
                        _ => unreachable!(),
                    };
                    let alpha = u64::from(opacity);
                    r += red as u64 * alpha;
                    g += green as u64 * alpha;
                    b += blue as u64 * alpha;
                    a += alpha;
                }
            }
            if a == 0 {
                continue;
            }
            let dx = if matches!(direction, 2 | 3 | 7 | 8) {
                tw - 1 - x
            } else {
                x
            };
            let dy = if matches!(direction, 3 | 4 | 6 | 7) {
                th - 1 - y
            } else {
                y
            };
            let i = 4 * if matches!(direction, 5..=8) {
                dx * width + dy
            } else {
                dy * width + dx
            };
            let n = ((bottom - top) * (right - left)) as u64;
            bgra[i..i + 4].copy_from_slice(&[
                (b / a) as u8,
                (g / a) as u8,
                (r / a) as u8,
                ((a + n / 2) / n) as u8,
            ]);
        }
    }
    out.write_all(&[9])?;
    out.write_all(&(width as u32).to_le_bytes())?;
    out.write_all(&(height as u32).to_le_bytes())?;
    out.write_all(&bgra)?;
    Ok(())
}

pub fn decode(path: &Path, preview: Option<&mut dyn Write>) -> Result<()> {
    let file = OpenOptions::new().read(true).share_mode(1).open(path)?;
    if file.metadata()?.len() > LIMIT as u64 {
        return Err("256 MB 이하의 이미지를 선택해 주세요.".into());
    }
    let input = BufReader::with_capacity(BUFFER, file);
    decode_input(path, input, preview, false)
}

pub fn decode_input(
    path: &Path,
    input: impl BufRead + Seek,
    preview: Option<&mut dyn Write>,
    from_archive: bool,
) -> Result<()> {
    let checked_size = |w: usize, h: usize, bytes| -> Result<usize> {
        if from_archive && (w > 16384 || h > 16384 || w * h > 24_000_000) {
            return Err(LARGE.into());
        }
        size(w, h, bytes)
    };
    let ext = path
        .extension()
        .and_then(|s| s.to_str())
        .unwrap_or_default();
    match ext.to_ascii_lowercase().as_str() {
        "jpg" | "jpeg" => {
            let options = DecoderOptions::default()
                .set_max_width(65535)
                .set_max_height(65535)
                .set_strict_mode(true);
            let mut decoder = JpegDecoder::new_with_options(input, options);
            decoder.decode_headers()?;
            let (w, h) = decoder.dimensions().ok_or(LARGE)?;
            checked_size(w, h, decoder.output_buffer_size())?;
            let pixels = decoder.decode()?;
            if let Some(out) = preview {
                thumbnail(out, &pixels, w, h, decoder.exif().map(Vec::as_slice))?;
            }
        }
        "png" => {
            let mut decoder = png::Decoder::new(input);
            if preview.is_some() {
                decoder.set_transformations(png::Transformations::normalize_to_color8());
            }
            let mut reader = decoder.read_info()?;
            let info = reader.info();
            let n = checked_size(
                info.width as usize,
                info.height as usize,
                reader.output_buffer_size(),
            )?;
            let mut buf = vec![0; n];
            if let Some(out) = preview {
                let frame = reader.next_frame(&mut buf)?;
                return thumbnail(
                    out,
                    &buf[..frame.buffer_size()],
                    frame.width as usize,
                    frame.height as usize,
                    reader.info().exif_metadata.as_deref(),
                );
            }
            let frames = info.animation_control.map_or(1, |a| {
                u64::from(a.num_frames) + u64::from(info.frame_control.is_none())
            });
            for _ in 0..frames {
                reader.next_frame(&mut buf)?;
            }
            reader.finish()?;
        }
        "webp" => {
            let mut decoder = image_webp::WebPDecoder::new(input)?;
            decoder.set_memory_limit(LIMIT);
            let (w, h) = decoder.dimensions();
            let n = checked_size(w as usize, h as usize, decoder.output_buffer_size())?;
            let mut buf = vec![0; n];
            if let Some(out) = preview {
                decoder.read_image(&mut buf)?;
                decoder.set_memory_limit(1 << 20);
                let exif = decoder.exif_metadata().ok().flatten();
                thumbnail(out, &buf, w as usize, h as usize, exif.as_deref())?;
            } else if decoder.is_animated() {
                for _ in 0..decoder.num_frames() {
                    decoder.read_frame(&mut buf)?;
                }
            } else {
                decoder.read_image(&mut buf)?;
            }
        }
        _ => return Err("JPG, PNG 또는 WebP 이미지를 선택해 주세요.".into()),
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rotated_gray() {
        let exif = b"Exif\0\0MM\0*\0\0\0\x08\0\x01\x01\x12\0\x03\0\0\0\x01\0\x06\0\0";
        let mut out = Vec::new();
        thumbnail(&mut out, &[20, 42], 2, 1, Some(exif)).unwrap();
        assert_eq!(
            out,
            [9, 1, 0, 0, 0, 2, 0, 0, 0, 20, 20, 20, 255, 42, 42, 42, 255]
        );
        assert_eq!(orientation(b"II*\0\xff\xff\xff\xff"), None);
    }
    #[test]
    fn tall_transparent() {
        let mut out = Vec::new();
        let pixels = [255, 0, 0, 0, 0, 0, 255, 255].repeat(512);
        thumbnail(&mut out, &pixels, 1, 1024, None).unwrap();
        assert_eq!(&out[..9], &[9, 1, 0, 0, 0, 0, 2, 0, 0]);
        assert_eq!(&out[9..], [255, 0, 0, 128].repeat(512));
    }
}
