#![forbid(unsafe_code)]
// Private worker. One versioned request per process. Binary protocol, little endian.
// Only the desktop app publishes outputs. No user paths or secrets in argv.
use std::{
    error::Error,
    fs::{self, File, OpenOptions},
    io::{self, BufReader, BufWriter, Read, Write},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicUsize, Ordering},
        mpsc,
    },
    thread,
};
use zip::{
    CompressionMethod, DateTime, ZipArchive, ZipWriter,
    write::{PreparedZipFile, SimpleFileOptions, ZipFileBuilder},
};

type Result<T> = std::result::Result<T, Box<dyn Error + Send + Sync>>;
const MIB: u64 = 1024 * 1024;
const REPARSE: u32 = 0x400;
const OPEN_LINK: u32 = 0x00200000;
const BUFFER: usize = 128 * 1024;
mod cover;
mod names;
mod streams;
const MAGIC: u32 = 0x36414f4d;

struct Limits {
    threads: usize,
    memory: u64,
    buffer: usize,
}
impl Limits {
    fn read(r: &mut impl Read) -> Result<Self> {
        let requested = u32_in(r)? as usize;
        let memory = u32_in(r)? as u64;
        let kib = u32_in(r)? as usize;
        if !matches!(kib, 128 | 512)
            || !(1..=64).contains(&requested)
            || !(8..=512).contains(&memory)
        {
            return Err("성능 설정 범위를 확인해 주세요.".into());
        }
        let threads = requested.min(thread::available_parallelism().map_or(1, usize::from));
        Ok(Self {
            threads,
            memory,
            buffer: kib * 1024,
        })
    }
    fn batch(&self) -> u64 {
        // Reserve codec space and leave headroom for Deflate expansion and Vec growth.
        (self.memory.saturating_sub(self.threads as u64) * MIB / 3)
            .min(self.threads as u64 * 8 * MIB)
    }
}

fn u32_in(r: &mut impl Read) -> io::Result<u32> {
    let mut buf = [0; 4];
    r.read_exact(&mut buf)?;
    Ok(u32::from_le_bytes(buf))
}
fn u64_in(r: &mut impl Read) -> io::Result<u64> {
    let mut buf = [0; 8];
    r.read_exact(&mut buf)?;
    Ok(u64::from_le_bytes(buf))
}
fn text(r: &mut impl Read) -> Result<String> {
    let n = u32_in(r)? as usize;
    if n > 131072 {
        return Err("경로가 너무 깁니다.".into());
    }
    let mut buf = vec![0; n];
    r.read_exact(&mut buf)?;
    Ok(String::from_utf8(buf)?)
}
fn tick(w: &mut impl Write, index: usize, bytes: u64, completed: usize) -> Result<()> {
    w.write_all(&[2])?;
    w.write_all(&(index as u32).to_le_bytes())?;
    w.write_all(&bytes.to_le_bytes())?;
    w.write_all(&(completed as u32).to_le_bytes())?;
    w.flush()?;
    Ok(())
}
// Count the logical output position above the file buffer. ZIP rewrites
// headers, so adding the sizes of all writes would overcount.
struct Tracked<'a, W> {
    writer: W,
    offset: &'a std::cell::Cell<u64>,
}
impl<W: Write> Write for Tracked<'_, W> {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        let n = self.writer.write(bytes)?;
        self.offset.set(self.offset.get() + n as u64);
        Ok(n)
    }
    fn flush(&mut self) -> io::Result<()> {
        self.writer.flush()
    }
}
impl<W: io::Seek> io::Seek for Tracked<'_, W> {
    fn seek(&mut self, to: io::SeekFrom) -> io::Result<u64> {
        let n = self.writer.seek(to)?;
        self.offset.set(n);
        Ok(n)
    }
}
fn packed(w: &mut impl Write, input: u64, output: u64) -> io::Result<()> {
    w.write_all(&[7])?;
    w.write_all(&input.to_le_bytes())?;
    w.write_all(&output.to_le_bytes())?;
    Ok(())
}

fn validate(name: &str) -> Result<()> {
    for part in name.split('/') {
        let stem = part
            .split('.')
            .next()
            .unwrap_or("")
            .trim_end()
            .to_ascii_uppercase();
        let device = matches!(
            stem.as_str(),
            "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
        ) || ["COM", "LPT"].iter().any(|s| {
            stem.strip_prefix(s).is_some_and(|suffix| {
                suffix.chars().count() == 1 && "0123456789¹²³".contains(suffix)
            })
        });
        if device
            || part.is_empty()
            || part.ends_with(['.', ' '])
            || part.chars().any(|c| c < ' ' || "\\:*?\"<>|".contains(c))
        {
            return Err("Windows에서 사용할 수 없는 경로입니다.".into());
        }
    }
    Ok(())
}

struct Source {
    path: PathBuf,
    name: String,
    folder: bool,
    size: u64,
    options: SimpleFileOptions,
}
impl Source {
    fn read(r: &mut impl Read, level: u32) -> Result<Self> {
        let path = PathBuf::from(text(r)?);
        let name = text(r)?;
        validate(&name)?;
        let folder = u32_in(r)? != 0;
        let size = u64_in(r)?;
        let dos = u32_in(r)?;
        let time = DateTime::try_from_msdos((dos >> 16) as u16, dos as u16).unwrap_or_default();
        let mut options = SimpleFileOptions::default()
            .last_modified_time(time)
            .large_file(size >= 4000 * MIB);
        if folder || size == 0 || level == 0 {
            options = options.compression_method(CompressionMethod::Stored);
        } else {
            options = options
                .compression_method(CompressionMethod::Deflated)
                .compression_level(Some(level as i64));
        }
        Ok(Self {
            path,
            name,
            folder,
            size,
            options,
        })
    }
    fn open(&self) -> Result<File> {
        let f = OpenOptions::new()
            .read(true)
            .custom_flags(OPEN_LINK)
            .share_mode(1)
            .open(&self.path)
            .map_err(|e| format!("{} ({})", self.name, e))?;
        let meta = f.metadata()?;
        if meta.file_attributes() & REPARSE != 0 || !meta.is_file() || meta.len() != self.size {
            return Err(format!("원본을 다시 확인해 주세요. {}", self.name).into());
        }
        Ok(f)
    }
    fn prepare(
        &self,
        buf: &mut [u8],
        mut advance: impl FnMut(u64) -> Result<()>,
    ) -> Result<Option<PreparedZipFile>> {
        if self.folder {
            return Ok(None);
        }
        let mut src = self.open()?;
        let mut file = ZipFileBuilder::new(&self.name, self.options)?;
        let mut read = 0u64;
        let mut published = 0;
        loop {
            let n = src.read(buf)?;
            if n == 0 {
                break;
            }
            file.write_all(&buf[..n])?;
            read += n as u64;
            if read - published >= MIB && read < self.size {
                advance(read - published)?;
                published = read;
            }
        }
        if read != self.size {
            return Err("원본 크기가 바뀌었습니다.".into());
        }
        let ready = file.finish()?;
        advance(read - published)?;
        Ok(Some(ready))
    }
}

// The writer consumes batches in input order. No unbounded queue of compressed files.
fn prepare_batch(
    items: &[Source],
    threads: usize,
    w: &mut impl Write,
    first: usize,
    mut bytes: u64,
) -> Result<Vec<Option<PreparedZipFile>>> {
    let next = AtomicUsize::new(0);
    thread::scope(|scope| {
        let mut tasks = Vec::new();
        let (tx, rx) = mpsc::sync_channel::<(usize, u64, bool)>(128);
        for _ in 0..threads.min(items.len()) {
            let tx = tx.clone();
            let next = &next;
            tasks.push(scope.spawn(move || -> Result<Vec<_>> {
                let mut buf = vec![0; BUFFER];
                let mut ready = Vec::new();
                loop {
                    let index = next.fetch_add(1, Ordering::Relaxed);
                    let Some(item) = items.get(index) else {
                        break;
                    };
                    let mut sent = 0;
                    let prepared = item.prepare(&mut buf, |delta| {
                        sent += delta;
                        tx.send((index, delta, sent == item.size))?;
                        Ok(())
                    })?;
                    if item.folder {
                        tx.send((index, 0, true))?;
                    }
                    ready.push((index, prepared));
                }
                Ok(ready)
            }));
        }
        drop(tx);
        let mut completed = first;
        for (index, delta, finished) in rx {
            bytes += delta;
            if finished {
                completed += 1;
            }
            if !finished || delta >= MIB || completed % 32 == 0 || completed == first + items.len()
            {
                tick(w, first + index, bytes, completed)?;
            }
        }
        let mut ordered: Vec<_> = (0..items.len()).map(|_| None).collect();
        for task in tasks {
            for (i, file) in task
                .join()
                .map_err(|_| "압축 작업 스레드가 종료되었습니다.")??
            {
                ordered[i] = file;
            }
        }
        Ok(ordered)
    })
}

fn pack(r: &mut impl Read, w: &mut impl Write, dest: &Path) -> Result<()> {
    let limits = Limits::read(r)?;
    let level = u32_in(r)?;
    let count = u32_in(r)?;
    let entries = (0..count)
        .map(|_| Source::read(r, level))
        .collect::<Result<Vec<_>>>()?;
    let threads = limits.threads;
    let batch = limits.batch();
    let file = File::create_new(dest)?;
    let offset = std::cell::Cell::new(0);
    let mut zip = ZipWriter::new(Tracked {
        writer: BufWriter::with_capacity(limits.buffer, file),
        offset: &offset,
    });
    let mut buf = vec![0; limits.buffer];
    let mut i = 0;
    let mut done = 0;
    while i < entries.len() {
        let mut end = i;
        let mut bytes = 0;
        while threads > 1
            && end < entries.len()
            && end - i < 1024
            && entries[end].size <= 16 * MIB
            && bytes + entries[end].size <= batch
        {
            bytes += entries[end].size;
            end += 1;
        }
        if end - i >= 2 && threads > 1 {
            let prepared = prepare_batch(&entries[i..end], threads, w, i, done)?;
            for entry in prepared {
                let src = &entries[i];
                match entry {
                    Some(file) => zip.add_prepared_file(file)?,
                    None => zip.add_directory(&src.name, src.options)?,
                }
                done += src.size;
                i += 1;
            }
            // Only pair bytes already handed to the writer with their input.
            packed(w, done, offset.get())?;
            w.flush()?;
        } else {
            let src = &entries[i];
            if src.folder {
                zip.add_directory(&src.name, src.options)?;
            } else {
                let mut input = src.open()?;
                zip.start_file(&src.name, src.options)?;
                let mut copied = 0;
                loop {
                    let n = input.read(&mut buf)?;
                    if n == 0 {
                        break;
                    }
                    zip.write_all(&buf[..n])?;
                    copied += n as u64;
                    if copied % MIB < n as u64 {
                        packed(w, done + copied, offset.get())?;
                        tick(w, i, done + copied, i)?;
                    }
                }
                if copied != src.size {
                    return Err("원본 크기가 바뀌었습니다.".into());
                }
                done += copied;
            }
            if i % 32 == 0 || src.size >= MIB {
                packed(w, done, offset.get())?;
            }
            tick(w, i, done, i + 1)?;
            i += 1;
        }
    }
    zip.finish()?.flush()?;
    packed(w, done, offset.get())?;
    Ok(())
}

type Reader = ZipArchive<BufReader<File>>;
fn directory(zip: &Reader, w: &mut impl Write, page: u32) -> Result<bool> {
    if zip.has_duplicate_names() {
        return Err("중복된 ZIP 항목이 있습니다.".into());
    }
    for i in 0..zip.len() {
        let e = zip.by_index_data(i)?;
        if e.encrypted()
            || !matches!(
                e.compression(),
                CompressionMethod::Stored | CompressionMethod::Deflated
            )
        {
            return Ok(false);
        }
        if e.is_symlink() || e.external_attributes() & REPARSE != 0 {
            return Err("링크 항목은 풀 수 없습니다.".into());
        }
        let name = names::decode(e.name_raw(), e.flags().as_u16(), page)?;
        // A Shift-JIS trail byte can be 0x5c even at the end of a file name.
        let folder = name.ends_with('/');
        let name = if folder {
            name.strip_suffix('/').unwrap_or(&name)
        } else {
            &name
        };
        validate(name)?;
        if folder && e.size() != 0 {
            return Err("폴더 크기가 올바르지 않습니다.".into());
        }
        w.write_all(&[1])?;
        w.write_all(&(name.len() as u32).to_le_bytes())?;
        w.write_all(name.as_bytes())?;
        w.write_all(&[folder as u8])?;
        w.write_all(&e.size().to_le_bytes())?;
        w.write_all(&e.compressed_size().to_le_bytes())?;
        let dos = e
            .last_modified()
            .map_or(0, |t| ((t.datepart() as u32) << 16) | t.timepart() as u32);
        w.write_all(&dos.to_le_bytes())?;
        w.write_all(&e.crc32().to_le_bytes())?;
    }
    Ok(true)
}

// Only ordinary directories below the app's new staging directory may be traversed.
fn output(root: &Path, name: &str, folder: bool) -> Result<Option<File>> {
    let mut path = root.to_path_buf();
    let mut parts = name.split('/').peekable();
    while let Some(part) = parts.next() {
        path.push(part);
        if parts.peek().is_none() && !folder {
            return Ok(Some(File::create_new(path)?));
        }
        let meta = match fs::symlink_metadata(&path) {
            Ok(meta) => meta,
            Err(e) if e.kind() == io::ErrorKind::NotFound => {
                // Another worker may have created this parent. Always inspect it again.
                if let Err(err) = fs::create_dir(&path) {
                    if err.kind() != io::ErrorKind::AlreadyExists {
                        return Err(err.into());
                    }
                }
                fs::symlink_metadata(&path)?
            }
            Err(e) => return Err(e.into()),
        };
        if !meta.is_dir() || meta.file_attributes() & REPARSE != 0 {
            return Err("연결된 폴더입니다.".into());
        }
    }
    Ok(None)
}

struct Selected {
    id: usize,
    name: String,
    size: u64,
    crc: u32,
    folder: bool,
}
fn selection(r: &mut impl Read) -> Result<(String, Vec<Selected>)> {
    let target = text(r)?;
    let root = Path::new(&target);
    if !target.is_empty()
        && (!root.is_absolute() || fs::symlink_metadata(root)?.file_attributes() & REPARSE != 0)
    {
        return Err("출력 위치가 올바르지 않습니다.".into());
    }
    let mut selected = Vec::new();
    for _ in 0..u32_in(r)? {
        selected.push(Selected {
            id: u32_in(r)? as usize,
            name: text(r)?,
            size: u64_in(r)?,
            crc: u32_in(r)?,
            folder: u32_in(r)? != 0,
        });
    }
    Ok((target, selected))
}
// Only a bounded preview may return bytes to the caller. Action 5 performs
// a full extraction for launch, with stricter checks on all ZIP entries.
fn check_stream(target: &str, items: &[Selected]) -> Result<()> {
    if !target.is_empty()
        || items.len() != 1
        || items[0].folder
        || items[0].size > 64 * MIB
    {
        return Err("단일 파일 범위를 확인해 주세요.".into());
    }
    Ok(())
}
fn preview_chunk(w: &mut impl Write, data: &[u8]) -> Result<()> {
    w.write_all(&[8])?;
    w.write_all(&(data.len() as u32).to_le_bytes())?;
    w.write_all(data)?;
    Ok(())
}
fn unpack(
    r: &mut impl Read,
    w: &mut impl Write,
    zip: Reader,
    path: &Path,
    action: u32,
) -> Result<()> {
    let preview = action == 4;
    let limits = Limits::read(r)?;
    let page = u32_in(r)?;
    let (target, selected) = selection(r)?;
    if preview {
        check_stream(&target, &selected)?;
    }
    if action == 5 && (target.is_empty() || selected.len() != zip.len()) {
        return Err("실행할 ZIP의 전체 목록을 확인할 수 없습니다.".into());
    }
    let root = Path::new(&target);
    if zip.has_duplicate_names() {
        return Err("중복된 ZIP 항목입니다.".into());
    }
    if selected.is_empty() {
        return Ok(());
    }
    let threads = limits
        .threads
        .min(selected.iter().filter(|s| !s.folder).count().max(1));
    let next = AtomicUsize::new(0);
    let root = (!target.is_empty()).then_some(root);
    // Share the parsed directory, but never a seek cursor. The original file
    // remains read-locked until every scoped worker releases its own handle.
    thread::scope(|scope| -> Result<()> {
        let (tx, rx) = mpsc::sync_channel::<(usize, u64, bool, Option<Vec<u8>>)>(if preview {
            2
        } else {
            128
        });
        let mut workers = Vec::new();
        for _ in 0..threads {
            let tx = tx.clone();
            let (zip, selected, next) = (&zip, &selected, &next);
            workers.push(scope.spawn(move || -> Result<()> {
                let result = (|| -> Result<()> {
                    let file = OpenOptions::new().read(true).share_mode(1).open(path)?;
                    let mut reader = BufReader::with_capacity(limits.buffer, file);
                    let mut buf = vec![0; limits.buffer];
                    loop {
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        let Some(s) = selected.get(index) else {
                            break;
                        };
                        let mut file = zip
                            .by_index_data(s.id)?
                            .with_reader(&mut reader, zip::read::ZipReadOptions::new())?;
                        validate(&s.name)?;
                        let name = names::decode(file.name_raw(), file.flags().as_u16(), page)?;
                        let kind = file.unix_mode().unwrap_or(0) & 0xf000;
                        let expected = if s.folder { 0x4000 } else { 0x8000 };
                        if file.size() != s.size
                            || file.crc32() != s.crc
                            || name.ends_with('/') != s.folder
                            || file.is_symlink()
                            || (action == 5
                                && ((kind != 0 && kind != expected)
                                    || (!s.folder && file.external_attributes() & 0x10 != 0)))
                            || file.external_attributes() & REPARSE != 0
                            || name.trim_end_matches('/') != s.name
                            || file.encrypted()
                        {
                            return Err("열어 둔 ZIP 파일이 바뀌었습니다.".into());
                        }
                        let mut out = match root {
                            Some(dir) => output(dir, &s.name, s.folder)?,
                            None => None,
                        };
                        let mut sent = 0;
                        let mut read = 0u64;
                        loop {
                            // Read to EOF even at the advertised size to force CRC verification.
                            let n = file
                                .read(&mut buf)
                                .map_err(|e| format!("{} ({})", s.name, e))?;
                            if n == 0 {
                                break;
                            }
                            read += n as u64;
                            if read > s.size {
                                return Err("예상한 크기를 넘었습니다.".into());
                            }
                            if let Some(f) = out.as_mut() {
                                f.write_all(&buf[..n])?;
                            }
                            if preview || (read - sent >= MIB && read < s.size) {
                                tx.send((
                                    index,
                                    read - sent,
                                    false,
                                    preview.then(|| buf[..n].to_vec()),
                                ))?;
                                sent = read;
                            }
                        }
                        if read != s.size {
                            return Err("압축 해제 크기가 다릅니다.".into());
                        }
                        tx.send((index, read - sent, true, None))?;
                    }
                    Ok(())
                })();
                if result.is_err() {
                    next.store(selected.len(), Ordering::Relaxed);
                }
                result
            }));
        }
        drop(tx);
        let mut done = 0;
        let mut complete = 0;
        for (index, bytes, finished, data) in rx {
            if let Some(chunk) = data {
                preview_chunk(w, &chunk)?;
            }
            done += bytes;
            if finished {
                complete += 1;
            }
            if !finished || bytes >= MIB || complete % 32 == 0 || complete == selected.len() {
                tick(w, index, done, complete)?;
            }
        }
        for task in workers {
            task.join()
                .map_err(|_| "압축 해제 스레드가 종료되었습니다.")??;
        }
        if complete != selected.len() {
            return Err("일부 항목을 처리하지 못했습니다.".into());
        }
        Ok(())
    })
}

fn run() -> Result<()> {
    let mut r = BufReader::new(io::stdin().lock());
    let mut w = BufWriter::new(io::stdout().lock());
    if u32_in(&mut r)? != MAGIC {
        return Err("프로토콜 버전을 확인해 주세요.".into());
    }
    let action = u32_in(&mut r)?;
    let path = PathBuf::from(text(&mut r)?);
    let codec = u32_in(&mut r)?;
    if codec != 0 {
        streams::run(action, codec, &path, &mut r, &mut w)?;
    } else {
        match action {
            1 => pack(&mut r, &mut w, &path)?,
            6 => cover::decode(&path, None)?,
            7 => cover::decode(&path, Some(&mut w))?,
            8 => {
                let n = u32_in(&mut r)? as usize;
                if !(1..=32 << 20).contains(&n) {
                    return Err("이미지 미리보기 크기 제한을 초과했습니다.".into());
                }
                let mut data = vec![0; n];
                r.read_exact(&mut data)?;
                cover::decode_input(&path, io::Cursor::new(data), Some(&mut w), true)?;
            }
            2..=5 => {
                let f = OpenOptions::new().read(true).share_mode(1).open(&path)?;
                let zip = ZipArchive::new(BufReader::with_capacity(BUFFER, f))?;
                if action == 2 {
                    let page = names::plan(&zip, u32_in(&mut r)?, &mut w)?;
                    if !directory(&zip, &mut w, page)? {
                        w.write_all(&[4])?;
                        w.flush()?;
                        return Ok(());
                    }
                } else {
                    unpack(&mut r, &mut w, zip, &path, action)?;
                }
            }
            _ => return Err("지원하지 않는 작업입니다.".into()),
        }
    }
    w.write_all(&[3])?;
    w.flush()?;
    Ok(())
}
fn main() {
    if let Err(err) = run() {
        eprintln!("{err}");
        std::process::exit(1)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn path_policy() {
        for s in [
            "../x",
            "C:/x",
            "/x",
            "a//b",
            "d/aux.txt",
            "x\\evil",
            "test:stream",
            "A/.. ",
            "NUL",
            "dir/COM1.log",
        ] {
            assert!(validate(s).is_err(), "{s}");
        }
        assert!(validate("자료/공백 이름.txt").is_ok());
    }
}
