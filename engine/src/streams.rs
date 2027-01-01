//! Standard frames. TAR is streamed through the codec, never unpacked by
//! a library to disk. All writes use the same staged path checks as ZIP.
use super::*;
use std::{cell::Cell, collections::HashMap, io::BufRead, time::UNIX_EPOCH};

struct ProgressReader<'a, R, W> {
    input: R,
    report: &'a mut W,
    packed: &'a Cell<u64>,
    index: usize,
    base: u64,
    read: u64,
}
impl<R: Read, W: Write> Read for ProgressReader<'_, R, W> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        if self.read >= MIB && self.read % MIB < buf.len() as u64 {
            packed(self.report, self.base + self.read, self.packed.get())?;
        }
        let n = self.input.read(buf)?;
        self.read += n as u64;
        if self.read % MIB < n as u64 {
            tick(self.report, self.index, self.base + self.read, self.index)
                .map_err(io::Error::other)?;
        }
        Ok(n)
    }
}

fn encode(
    input: &[Source],
    tarred: bool,
    encoder: &mut impl Write,
    offset: &Cell<u64>,
    w: &mut impl Write,
) -> Result<()> {
    if !tarred {
        let file = input[0].open()?;
        let mut src = ProgressReader {
            input: BufReader::with_capacity(BUFFER, file),
            report: &mut *w,
            packed: offset,
            index: 0,
            base: 0,
            read: 0,
        };
        let n = io::copy(&mut src, encoder)?;
        if n != input[0].size {
            return Err("원본 크기가 바뀌었습니다.".into());
        }
        return tick(w, 0, n, 1);
    }
    let mut tar = tar::Builder::new(encoder);
    let mut done = 0;
    for (i, s) in input.iter().enumerate() {
        let file = if s.folder { None } else { Some(s.open()?) };
        let mut header = tar::Header::new_gnu();
        header.set_size(s.size);
        header.set_entry_type(if s.folder {
            tar::EntryType::Directory
        } else {
            tar::EntryType::Regular
        });
        header.set_mode(if s.folder { 0o755 } else { 0o644 });
        let attr = match file.as_ref() {
            Some(f) => f.metadata()?,
            None => fs::symlink_metadata(&s.path)?,
        };
        if attr.file_attributes() & REPARSE != 0 || attr.is_dir() != s.folder {
            return Err("원본 경로를 다시 확인해 주세요.".into());
        }
        header.set_mtime(
            attr.modified()?
                .duration_since(UNIX_EPOCH)
                .unwrap_or_default()
                .as_secs(),
        );
        if let Some(f) = file {
            let mut reader = ProgressReader {
                input: BufReader::with_capacity(BUFFER, f),
                report: &mut *w,
                packed: offset,
                index: i,
                base: done,
                read: 0,
            };
            tar.append_data(&mut header, &s.name, &mut reader)?;
            if reader.read != s.size {
                return Err("원본 크기가 바뀌었습니다.".into());
            }
        } else {
            tar.append_data(&mut header, &s.name, io::empty())?;
        }
        done += s.size;
        if i % 32 == 0 || s.size >= MIB {
            packed(w, done, offset.get())?;
        }
        tick(w, i, done, i + 1)?;
    }
    tar.finish()?;
    Ok(())
}
fn pack(codec: u32, path: &Path, r: &mut impl Read, w: &mut impl Write) -> Result<()> {
    let limits = Limits::read(r)?;
    let level = u32_in(r)?;
    let count = u32_in(r)?;
    let entries = (0..count)
        .map(|_| Source::read(r, 0))
        .collect::<Result<Vec<_>>>()?;
    let tarred = codec >= 4;
    if entries.is_empty() || (!tarred && (entries.len() != 1 || entries[0].folder)) {
        return Err("여러 파일이나 폴더는 TAR로 묶어 주세요.".into());
    }
    let offset = Cell::new(0);
    let mut dest = Tracked {
        writer: BufWriter::with_capacity(limits.buffer, File::create_new(path)?),
        offset: &offset,
    };
    if codec & 3 == 1 {
        let mut encoder = zstd::stream::write::Encoder::new(
            &mut dest,
            match level {
                1 => 1,
                5 => 3,
                9 => 12,
                _ => return Err("압축 수준을 확인해 주세요.".into()),
            },
        )?;
        encoder.include_checksum(true)?;
        if !tarred {
            encoder.set_pledged_src_size(Some(entries[0].size))?;
        }
        encode(&entries, tarred, &mut encoder, &offset, w)?;
        encoder.finish()?;
    } else {
        let mut builder = lz4::EncoderBuilder::new();
        builder.level(match level {
            1 => 0,
            5 => 3,
            9 => 9,
            _ => return Err("압축 수준을 확인해 주세요.".into()),
        });
        if !tarred {
            builder.content_size(entries[0].size);
        }
        let mut encoder = builder.build(&mut dest)?;
        encode(&entries, tarred, &mut encoder, &offset, w)?;
        encoder.finish().1?;
    }
    dest.flush()?;
    packed(w, entries.iter().map(|s| s.size).sum(), offset.get())?;
    Ok(())
}

struct Counted<'a> {
    file: File,
    position: &'a Cell<u64>,
}
impl Read for Counted<'_> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let n = self.file.read(buf)?;
        self.position.set(self.position.get() + n as u64);
        Ok(n)
    }
}

struct Scan<'a, W> {
    position: &'a Cell<u64>,
    sent: u64,
    w: &'a mut W,
    index: usize,
    completed: usize,
    target: String,
    preview: bool,
    wanted: Option<HashMap<usize, Selected>>,
    buf: Vec<u8>,
}
impl<W: Write> Scan<'_, W> {
    fn progress(&mut self, force: bool) -> Result<()> {
        let read = self.position.get();
        if force || read - self.sent >= MIB {
            self.w.write_all(&[6])?;
            self.w.write_all(&read.to_le_bytes())?;
            self.w.write_all(&(self.completed as u32).to_le_bytes())?;
            self.w.flush()?;
            self.sent = read;
        }
        Ok(())
    }
    fn item(
        &mut self,
        name: &str,
        folder: bool,
        size: Option<u64>,
        mtime: u64,
        src: &mut impl Read,
    ) -> Result<()> {
        validate(name)?;
        if name.len() > 131072 || (folder && size != Some(0)) {
            return Err("잘못된 TAR 항목입니다.".into());
        }
        let selection = self.wanted.as_mut().and_then(|set| set.remove(&self.index));
        let mut out = None;
        let mut expected = size;
        if let Some(s) = &selection {
            if name != s.name || folder != s.folder || size.is_some_and(|n| n != s.size) {
                return Err("열어 둔 압축 파일이 바뀌었습니다.".into());
            }
            expected = Some(s.size);
            if !self.target.is_empty() {
                out = output(Path::new(&self.target), name, folder)?;
            }
        }
        let mut n = 0u64;
        loop {
            let len = src.read(&mut self.buf)?;
            if len == 0 {
                break;
            }
            n = n
                .checked_add(len as u64)
                .ok_or("크기 범위를 초과했습니다.")?;
            if expected.is_some_and(|limit| n > limit) {
                return Err("예상 크기를 초과했습니다.".into());
            }
            if self.preview && selection.is_some() {
                preview_chunk(self.w, &self.buf[..len])?;
            }
            if let Some(f) = &mut out {
                f.write_all(&self.buf[..len])?;
            }
            self.progress(false)?;
        }
        if expected.is_some_and(|v| v != n) {
            return Err("파일이 잘렸거나 크기가 다릅니다.".into());
        }
        if self.wanted.is_none() {
            self.w.write_all(&[1])?;
            self.w.write_all(&(name.len() as u32).to_le_bytes())?;
            self.w.write_all(name.as_bytes())?;
            self.w.write_all(&[folder as u8])?;
            self.w.write_all(&n.to_le_bytes())?;
            self.w.write_all(&mtime.to_le_bytes())?;
        }
        if selection.is_some() || self.wanted.is_none() {
            self.completed += 1;
        }
        self.index += 1;
        Ok(())
    }
    fn tar(&mut self, src: &mut impl Read) -> Result<()> {
        let mut ar = tar::Archive::new(&mut *src);
        let mut long = None;
        let mut extension = false;
        // Bound extended headers before allocating and reject ambiguous alternate sizes.
        for entry in ar.entries()?.raw(true) {
            let mut entry = entry?;
            let kind = entry.header().entry_type();
            let size = entry.size();
            if kind.is_gnu_longname() || kind.is_pax_local_extensions() {
                if extension || size > MIB {
                    return Err("지원하지 않는 TAR 확장 헤더입니다.".into());
                }
                extension = true;
                if kind.is_gnu_longname() {
                    let mut path = Vec::new();
                    entry.read_to_end(&mut path)?;
                    if path.last() == Some(&0) {
                        path.pop();
                    }
                    long = Some(path);
                } else if let Some(pairs) = entry.pax_extensions()? {
                    for pair in pairs {
                        let pair = pair?;
                        match pair.key_bytes() {
                            b"path" if long.is_none() => long = Some(pair.value_bytes().to_vec()),
                            b"path" | b"size" | b"linkpath" => {
                                return Err("지원하지 않는 TAR 경로 또는 크기 지정입니다.".into());
                            }
                            k if k.starts_with(b"GNU.sparse") => {
                                return Err("희소 파일은 지원하지 않습니다.".into());
                            }
                            _ => (),
                        }
                    }
                }
                continue;
            }
            let folder = kind.is_dir();
            if !folder && !kind.is_file() {
                return Err("링크 및 특수 TAR 항목은 지원하지 않습니다.".into());
            }
            extension = false;
            let raw = long
                .take()
                .unwrap_or_else(|| entry.path_bytes().into_owned());
            let mut name = std::str::from_utf8(&raw)?;
            while let Some(s) = name.strip_prefix("./") {
                name = s;
            }
            if folder && (name == "." || name.is_empty()) && size == 0 {
                continue;
            }
            if folder {
                name = name.strip_suffix('/').unwrap_or(name);
            }
            self.item(
                name,
                folder,
                Some(size),
                entry.header().mtime().unwrap_or(0),
                &mut entry,
            )?;
        }
        if extension {
            return Err("TAR 헤더가 잘렸습니다.".into());
        }
        // Consume the frame trailer so the decoder verifies its checksum.
        loop {
            let len = src.read(&mut self.buf)?;
            if len == 0 {
                break;
            }
            if self.buf[..len].iter().any(|b| *b != 0) {
                return Err("TAR 끝에 추가 데이터가 있습니다.".into());
            }
            self.progress(false)?;
        }
        Ok(())
    }
    fn decode(&mut self, src: &mut impl Read, path: &Path, tarred: bool) -> Result<()> {
        if tarred {
            self.tar(src)?;
        } else {
            let name = path
                .file_stem()
                .and_then(|n| n.to_str())
                .ok_or("파일명을 확인해 주세요.")?;
            self.item(name, false, None, 0, src)?;
        }
        if self.wanted.as_ref().is_some_and(|set| !set.is_empty()) {
            return Err("선택한 파일이 없습니다.".into());
        }
        self.progress(true)
    }
}

pub(super) fn run(
    action: u32,
    codec: u32,
    path: &Path,
    r: &mut impl Read,
    w: &mut impl Write,
) -> Result<()> {
    if !matches!(codec, 1 | 2 | 5 | 6) {
        return Err("지원하지 않는 압축 형식입니다.".into());
    }
    if action == 1 {
        return pack(codec, path, r, w);
    }
    let (target, wanted, buffer) = match action {
        2 => (String::new(), None, BUFFER),
        3..=5 => {
            let limits = Limits::read(r)?;
            let (target, items) = selection(r)?;
            if action == 4 {
                check_stream(&target, &items)?;
            }
            let mut wanted = HashMap::new();
            for item in items {
                if wanted.insert(item.id, item).is_some() {
                    return Err("중복된 선택 항목입니다.".into());
                }
            }
            (target, Some(wanted), limits.buffer)
        }
        _ => return Err("지원하지 않는 작업입니다.".into()),
    };
    let file = OpenOptions::new().read(true).share_mode(1).open(path)?;
    let pos = Cell::new(0);
    let mut input = BufReader::with_capacity(
        buffer,
        Counted {
            file,
            position: &pos,
        },
    );
    let magic = if codec & 3 == 1 {
        [0x28, 0xb5, 0x2f, 0xfd]
    } else {
        [4, 0x22, 0x4d, 0x18]
    };
    if !input.fill_buf()?.starts_with(&magic) {
        return Err("압축 파일의 헤더를 확인해 주세요.".into());
    }
    let mut scan = Scan {
        position: &pos,
        sent: 0,
        w,
        index: 0,
        completed: 0,
        target,
        preview: action == 4,
        wanted,
        buf: vec![0; buffer],
    };
    let count = scan.wanted.as_ref().map_or(0, HashMap::len);
    if codec & 3 == 1 {
        let mut decoder = zstd::stream::read::Decoder::with_buffer(input)?;
        decoder.window_log_max(27)?;
        scan.decode(&mut decoder, path, codec >= 4)?;
    } else {
        let mut decoder = lz4::Decoder::new(input)?;
        scan.decode(&mut decoder, path, codec >= 4)?;
        let (mut input, result) = decoder.finish();
        result.map_err(|_| "LZ4 파일이 잘렸습니다.")?;
        if !input.fill_buf()?.is_empty() {
            return Err("여러 LZ4 프레임은 지원하지 않습니다.".into());
        }
    }
    if action == 5 && (scan.target.is_empty() || scan.index != count) {
        return Err("실행할 압축 파일의 전체 목록을 확인할 수 없습니다.".into());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    fn check(bytes: &[u8]) -> Result<()> {
        let mut out = Vec::new();
        let mut scan = Scan {
            position: &Cell::new(0),
            sent: 0,
            w: &mut out,
            index: 0,
            completed: 0,
            target: String::new(),
            preview: false,
            wanted: None,
            buf: vec![0; 4096],
        };
        scan.tar(&mut &*bytes)
    }
    fn fixture(name: &str, kind: tar::EntryType) -> Vec<u8> {
        let mut header = tar::Header::new_gnu();
        header.set_size(0);
        header.set_entry_type(kind);
        header.as_mut_bytes()[..name.len()].copy_from_slice(name.as_bytes());
        header.set_cksum();
        let mut fixture = header.as_bytes().to_vec();
        fixture.resize(1536, 0);
        fixture
    }
    #[test]
    fn tar_policy() {
        for n in [
            "../test",
            "./../test",
            "/x",
            "file:etc",
            "hello/NUL",
            "a/../b",
        ] {
            assert!(check(&fixture(n, tar::EntryType::Regular)).is_err(), "{n}");
        }
        for k in [
            tar::EntryType::Symlink,
            tar::EntryType::Link,
            tar::EntryType::Block,
        ] {
            assert!(check(&fixture("item", k)).is_err());
        }
        assert!(check(&fixture("./folder/doc.txt", tar::EntryType::Regular)).is_ok());
        let mut extra = fixture("item", tar::EntryType::Regular);
        extra.push(1);
        assert!(check(&extra).is_err());
    }
}
