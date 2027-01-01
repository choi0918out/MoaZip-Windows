//! Decode a selected source in the worker. The caller holds the file open,
//! checks the exact image boundary and copies the original bytes unchanged.
use super::{BUFFER, OpenOptions, OpenOptionsExt, Path, Result};
use std::io::BufReader;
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

pub fn validate(path: &Path) -> Result<()> {
    let file = OpenOptions::new().read(true).share_mode(1).open(path)?;
    if file.metadata()?.len() > LIMIT as u64 {
        return Err("256 MB 이하의 이미지를 선택해 주세요.".into());
    }
    let input = BufReader::with_capacity(BUFFER, file);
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
            size(w, h, decoder.output_buffer_size())?;
            decoder.decode()?;
        }
        "png" => {
            let mut reader = png::Decoder::new(input).read_info()?;
            let info = reader.info();
            let n = size(
                info.width as usize,
                info.height as usize,
                reader.output_buffer_size(),
            )?;
            let mut buf = vec![0; n];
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
            let mut buf = vec![0; size(w as usize, h as usize, decoder.output_buffer_size())?];
            if decoder.is_animated() {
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
