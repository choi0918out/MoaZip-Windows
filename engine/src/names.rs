//! ZIP file-name decisions are taken once, before listing. Extraction receives
//! the exact selected page and verifies each path against that listing.
use super::{Reader, Result};
use chardetng::{EncodingDetector, Iso2022JpDetection, Utf8Detection};
use encoding_rs::{
    BIG5, EUC_KR, Encoding, GBK, SHIFT_JIS, UTF_8, WINDOWS_874, WINDOWS_1251, WINDOWS_1252,
};
use std::io::Write;

const PAGES: [(u32, &Encoding); 8] = [
    (65001, UTF_8),
    (949, EUC_KR),
    (932, SHIFT_JIS),
    (936, GBK),
    (950, BIG5),
    (1251, WINDOWS_1251),
    (874, WINDOWS_874),
    (1252, WINDOWS_1252),
];

fn encoding(page: u32) -> Result<&'static Encoding> {
    PAGES
        .iter()
        .find(|(cp, _)| *cp == page)
        .map(|x| x.1)
        .ok_or_else(|| "지원하지 않는 파일명 인코딩입니다.".into())
}

fn guess(sample: &[u8]) -> u32 {
    if std::str::from_utf8(sample).is_ok() {
        return 65001;
    }
    let mut detector = EncodingDetector::new(Iso2022JpDetection::Deny);
    detector.feed(sample, true);
    let detected = detector.guess(None, Utf8Detection::Deny);
    let usable = |e: &'static Encoding| {
        e.decode_without_bom_handling_and_without_replacement(sample)
            .is_some()
    };
    let chosen = PAGES
        .iter()
        .find(|(_, e)| *e == detected && usable(e))
        .or_else(|| PAGES.iter().find(|(_, e)| usable(e)))
        .map_or(1252, |x| x.0);
    // Short all-kanji names can look like rare extended Hangul in Windows-949.
    // Prefer Shift-JIS when every non-ASCII pair has a Japanese low lead byte
    // and decodes to kanji. Longer names retain the statistical detector.
    if matches!(chosen, 949 | 1252) {
        let mut bytes = sample.iter().copied();
        let mut n = 0;
        let mut low_leads = true;
        while let Some(b) = bytes.next() {
            if b.is_ascii() {
                continue;
            }
            if !(0x81..=0x9f).contains(&b) || bytes.next().is_none() {
                low_leads = false;
                break;
            }
            n += 1;
        }
        if low_leads
            && (2..=6).contains(&n)
            && SHIFT_JIS
                .decode_without_bom_handling_and_without_replacement(sample)
                .is_some_and(|s| {
                    s.chars()
                        .all(|c| c.is_ascii() || ('\u{4e00}'..='\u{9fff}').contains(&c))
                })
        {
            return 932;
        }
    }
    chosen
}

pub fn plan(zip: &Reader, requested: u32, w: &mut impl Write) -> Result<u32> {
    // Never truncate a multibyte name. The detector sees only unmarked,
    // non-ASCII names.
    let mut sample = Vec::new();
    let mut example = Vec::new();
    for i in 0..zip.len() {
        let e = zip.by_index_data(i)?;
        if e.flags().as_u16() & 0x800 != 0 || e.name_raw().is_ascii() {
            continue;
        }
        if example.is_empty() || (example.len() < 16 && e.name_raw().len() > example.len()) {
            example = e.name_raw().to_vec();
        }
        sample.extend_from_slice(e.name_raw());
        sample.push(b'\n');
        if sample.len() >= 65536 {
            break;
        }
    }
    let auto = guess(&sample);
    let page = if requested == 0 || sample.is_empty() {
        auto
    } else {
        requested
    };
    encoding(page)?;
    w.write_all(&[5])?;
    w.write_all(&auto.to_le_bytes())?;
    w.write_all(&page.to_le_bytes())?;
    // Send the small menu sample decoded by the same codecs as the listing.
    w.write_all(&[if example.is_empty() {
        0
    } else {
        PAGES.len() as u8
    }])?;
    if !example.is_empty() {
        for (cp, _) in PAGES {
            let preview = decode(&example, 0, cp).unwrap_or_default();
            w.write_all(&cp.to_le_bytes())?;
            w.write_all(&(preview.len() as u32).to_le_bytes())?;
            w.write_all(preview.as_bytes())?;
        }
    }
    Ok(page)
}

pub fn decode(raw: &[u8], flags: u16, page: u32) -> Result<String> {
    // zip-rs sets bit 11 for a verified Info-ZIP Unicode Path field as well.
    let enc = if flags & 0x800 != 0 {
        UTF_8
    } else {
        encoding(page)?
    };
    let name = enc
        .decode_without_bom_handling_and_without_replacement(raw)
        .ok_or("이 인코딩으로 읽을 수 없는 파일명이 있습니다. 다른 인코딩을 선택해 주세요.")?;
    // 0x5c can be the second byte of a Shift-JIS character. Normalize only after decoding.
    Ok(name.replace('\\', "/"))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn unicode_and_separators() {
        assert_eq!(
            decode("한글.txt".as_bytes(), 0x800, 932).unwrap(),
            "한글.txt"
        );
        assert_eq!(decode(b"dir\\\x83\x5c.txt", 0, 932).unwrap(), "dir/ソ.txt");
        assert!(decode(&[0xff], 0, 65001).is_err());
    }
    #[test]
    fn detection_samples() {
        for (cp, text) in [
            (949, "가족사진/한국어 파일 이름과 설명서.txt"),
            (932, "東京.txt"),
            (932, "日本語のファイル/取り扱い説明書と写真.txt"),
            (936, "压缩文件/简体中文使用说明书和图片.txt"),
            (950, "壓縮檔案/繁體中文使用說明書與圖片.txt"),
            (1251, "Документы/Описание программы.txt"),
            (1252, "Français/résumé de Noël et fête.txt"),
            (874, "รูปภาพ/เอกสารภาษาไทย.txt"),
            (65001, "한글과 日本語/사진.jpg"),
        ] {
            let (bytes, _, bad) = encoding(cp).unwrap().encode(text);
            assert!(!bad);
            assert_eq!(decode(&bytes, 0, cp).unwrap(), text);
            assert_eq!(guess(&bytes), cp, "{text}");
        }
    }
}
