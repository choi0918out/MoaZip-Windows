using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Moa {
    public sealed partial class Entry {
        public uint Id;
        public uint Crc;
        public string Relative {get;set;}
        public string Source;
        public string Name {get { return Path.GetFileName(Relative); }}
        public string Parent {get {return Path.GetDirectoryName(Relative);}}
        public bool Folder {get;set;}
        // Implicit directories only exist in the browser. Their Id identifies a descendant for name decoding.
        internal bool ImplicitFolder {get;set;}
        public bool Encrypted {get;set;}
        public long Size {get;set;}
        public long Packed {get;set;}
        public DateTime Modified {get;set;}
        public string SizeText {get{return Folder?"—":Bytes(Size);}}
        public string PackedText {get{return Folder?"—":Bytes(Packed);}}
        public string TimeText {get{return Modified==default(DateTime)?"—":Modified.ToString("yyyy-MM-dd HH:mm");}}
        public static string Bytes(long n) {
            if(n<0) return "—";
            double b=n; int i=0;
            while(b>=1024 && i<5){ b/=1024; i++; }
            return b.ToString("0.##")+" "+new[]{"B","KB","MB","GB","TB","PB"}[i];
        }
    }
    public class NeedPassword : IOException {
        public NeedPassword() : base("비밀번호를 확인해 주세요. 파일이 손상된 경우에도 이 오류가 나타날 수 있습니다.") {}
    }
    public class Job : IPassword {
        public CancellationToken Token;
        public Action<int,string> Report;
        public string Secret;
        public bool Asked;
        internal Exception Error;
        internal Performance Settings=new Performance();
        internal OutputPlan Output=new OutputPlan();
        internal Plan LastPlan;
        internal Transfer Meter {get;set;}
        internal Storage Route;
        internal Plan Configure(int files,bool unpack,int items,string engine) {
            LastPlan=Settings.Choose(Machine.Read(),files,unpack);
            Route.Adjust(LastPlan,Settings.Mode,unpack);
            if(Meter!=null)Meter.Begin(Route,LastPlan.Threads,items,engine,Settings.Mode);
            return LastPlan;
        }
        internal int Completed;
        internal void Record(long done,long size,string item,int count) {
            if(Meter!=null)Meter.Record(done,size,item,count);
            if(Report!=null)Report(size<=0?100:(int)Math.Min(100,100.0*done/size),item);
        }
        long total;
        string current="";
        public void Password(out string s) {
            Asked=true; s=Secret;
            if(String.IsNullOrEmpty(s)) throw new NeedPassword();
        }
        public void SetTotal(long n) {total=n;if(Meter!=null)Meter.Record(0,n,null,Completed);}
        public void SetCompleted(IntPtr done) {
            Token.ThrowIfCancellationRequested();
            if(done!=IntPtr.Zero){
                long bytes=Marshal.ReadInt64(done);
                if(bytes>=0)Record(bytes,total,current,Completed);
            }
        }
        public void Item(string s) { Token.ThrowIfCancellationRequested(); current=s; }
        internal void Check(int hr,string msg) {
            Token.ThrowIfCancellationRequested();
            if(Error!=null) throw Error;
            if(hr==0) return;
            if(Asked && (Secret==null || hr==1 || hr==unchecked((int)0x80004005))) throw new NeedPassword();
            if(hr<0 && hr!=unchecked((int)0x80004005)) msg+="\n"+Marshal.GetExceptionForHR(hr).Message;
            throw new IOException(msg);
        }
    }
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Opening : Job, IOpening {
        public void SetTotal(IntPtr files,IntPtr bytes){ Token.ThrowIfCancellationRequested(); }
        public void SetCompleted(IntPtr files,IntPtr bytes){ Token.ThrowIfCancellationRequested(); }
    }
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Packing : Job, IUpdate, IPassword2, IDisposable {
        internal List<Entry> Items;
        readonly List<Input> inputs=new List<Input>();
        long bytesRead,highWater;
        internal void TrackOutput(long position) {
            if(Meter==null || position<=highWater)return;
            highWater=position;
            long consumed=Interlocked.Read(ref bytesRead);
            if(consumed>=1048576 || highWater>=65536)Meter.Packed(consumed,position);
        }
        public void Password2(out int defined,out string s) { s=Secret; defined=String.IsNullOrEmpty(s)?0:1; }
        public void GetUpdateItemInfo(uint id,IntPtr data,IntPtr props,IntPtr old) {
            Token.ThrowIfCancellationRequested();
            // Existing entries keep their archive index so the writer can reuse compressed data.
            var item=Items[(int)id];
            bool reuse=item.Source==null;
            if(data!=IntPtr.Zero) Marshal.WriteInt32(data,reuse?0:1);
            if(props!=IntPtr.Zero) Marshal.WriteInt32(props,reuse?0:1);
            if(old!=IntPtr.Zero) Marshal.WriteInt32(old,reuse?(int)item.Id:-1);
        }
        public void GetProperty(uint id,uint prop,out Prop v) {
            Entry e=Items[(int)id];
            switch(prop) {
                case 3: v=Prop.Text(e.Relative); break;
                case 6: v=Prop.Bool(e.Folder); break;
                case 7: v=new Prop{Type=21,Value=e.Size}; break;
                case 9: v=Prop.Number(e.Folder?16:32); break;
                case 12: v=new Prop{Type=64,Value=e.Modified.ToFileTimeUtc()}; break;
                case 21: v=Prop.Bool(false); break;
                default: v=new Prop(); break;
            }
        }
        public void GetStream(uint id,out IRead stream) {
            Entry e=Items[(int)id]; Item(e.Relative);
            stream=null;
            if(e.Folder || e.Source==null) return;
            try {
                Archive.NoLink(e.Source);
                var f=File.OpenRead(e.Source);
                var reader=new Input(f,Token,true);
                if(Meter!=null)reader.OnRead=n=>Interlocked.Add(ref bytesRead,n);
                lock(inputs) inputs.Add(reader);
                if(f.Length!=e.Size || File.GetLastWriteTime(e.Source)!=e.Modified) throw new IOException("작업 중 파일이 바뀌었습니다.\n"+e.Source);
                stream=new Sequential(reader);
            } catch(Exception ex) { Error=ex; throw; }
        }
        public void SetOperationResult(int result) {
            if(result!=0) throw Error=new IOException("압축 중 오류가 발생했습니다.");
            int done=Interlocked.Increment(ref Completed);
            if(Meter!=null)Meter.Record(0,0,null,done);
        }
        public void Dispose() { foreach(var s in inputs) s.Dispose(); }
    }

    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Unpacking : Job, IExtract, IDisposable {
        internal List<Entry> Items;
        internal Stream Preview {get;set;}
        internal long PreviewSize {get;private set;}
        internal string Root;
        internal HashSet<uint> Wanted;
        internal string Zone;
        internal int Done;
        Entry item;
        Output writer;
        string path;
        public void GetStream(uint id,out IWrite stream,int mode) {
            Dispose(); stream=null; path=null;
            item=Items[(int)id]; Item(item.Relative);
            if(mode!=0 || !Wanted.Contains(id)) return;
            try {
                if(Preview!=null) {
                    writer=new Output(Preview,Token,item.Size);
                    stream=writer;
                    return;
                }
                if(Root==null)return;
                path=Archive.SafePath(Root,item.Relative);
                string dir=item.Folder?path:Path.GetDirectoryName(path);
                Directory.CreateDirectory(dir);
                Archive.CheckParents(dir);
                if(!item.Folder) {
                    writer=new Output(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None),Token,item.Size<0?long.MaxValue:item.Size);
                    stream=writer;
                }
            } catch(Exception ex) { Error=ex; throw; }
        }
        public void PrepareOperation(int mode) {Token.ThrowIfCancellationRequested();}
        public void SetOperationResult(int result) {
            try {
                Dispose();
                if(result!=0) {
                    if(result==9 || (item.Encrypted && (result==2 || result==3))) throw new NeedPassword();
                    throw new InvalidDataException((result==1?"지원하지 않는 압축 방식입니다.":"파일이 손상되었거나 분할 파일이 부족합니다.")+"\n"+item.Relative);
                }
                if(path!=null && !item.Folder) {
                    if(item.Size>=0 && new FileInfo(path).Length!=item.Size) throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                    if(Zone!=null) Archive.Mark(path,Zone);
                    if(item.Modified!=default(DateTime)) File.SetLastWriteTime(path,item.Modified);
                }
                if(Wanted.Contains(item.Id) && (Root==null || path!=null)) {
                    Done++;Completed=Done;
                    if(Meter!=null)Meter.Record(0,0,item.Relative,Done);
                }
            } catch(Exception ex) { Error=ex; throw; }
        }
        public void Dispose() {
            if(writer==null)return;
            if(Preview!=null)PreviewSize=Preview.Position;
            writer.Dispose(); writer=null;
        }
    }
    internal enum ExtractMode { Folder, Smart, Here }
    public partial class Archive {
        public const string Filter="압축 파일|*.zip;*.zst;*.zstd;*.tzst;*.lz4;*.7z;*.7z.001;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.cab;*.iso;*.jar;*.zipx;*.apk;*.epub|ZIP·7Z가 붙은 이미지|*.jpg;*.jpeg;*.png;*.webp|모든 파일|*.*";
        // FileName always identifies the physical source, including for zone and overwrite protection.
        public string FileName {get;private set;}
        byte[] embedded;
        internal string InnerName {get;private set;}
        internal string DisplayPath {get{return InnerName==null?FileName:Path.Combine(Path.GetDirectoryName(FileName),InnerName);}}
        public readonly List<Entry> Items=new List<Entry>();
        public long Length;
        DateTime stamp;
        List<DateTime> volumes;
        int format;
        long imageStart;
        string imageKind;
        internal ZipNames Names {get;private set;}
        public bool UsesRust {get;private set;}
        internal int Codec {get;private set;}
        internal string Engine {get{return UsesRust?RustZip.Engine(Codec):"7-Zip";}}
        static string FormatName(string path) {
            if(Volumes.First(path))return "7Z 분할";
            int codec=StreamType(path);
            switch(codec) {
                case 1:return "Zstandard";
                case 2:return "LZ4";
                case 5:return "TAR + Zstandard";
                case 6:return "TAR + LZ4";
            }
            return Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        }
        static string LevelName(int level){
            switch(level){case 0:return "저장만";case 1:return "빠르게";case 5:return "표준";case 9:return "최대";}
            return "수준 "+level;
        }
        internal static int StreamType(string path) {
            string suffix=Path.GetExtension(path).ToLowerInvariant();
            if(suffix==".tzst")return 5;
            int kind=suffix==".zst" || suffix==".zstd"?1:suffix==".lz4"?2:0;
            if(kind==0)return 0;
            return kind+(Path.GetFileNameWithoutExtension(path).EndsWith(".tar",StringComparison.OrdinalIgnoreCase)?4:0);
        }
        internal static string Stem(string path) {
            string stem=Path.GetFileNameWithoutExtension(path);
            if(StreamType(path)>=4 && !path.EndsWith(".tzst",StringComparison.OrdinalIgnoreCase))
                stem=Path.GetFileNameWithoutExtension(stem);
            return stem;
        }
        Archive(string file) { FileName=Path.GetFullPath(file); }

        static readonly Regex Reserved=new Regex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static string Validate(string relative) {
            if(String.IsNullOrEmpty(relative)) throw new InvalidDataException("파일 이름이 없습니다.");
            foreach(string part in relative.Split('\\')) {
                if(part.Length==0 || part.Length>255 || part.EndsWith(".") || part.EndsWith(" ") ||
                   part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || Reserved.IsMatch(part))
                    throw new InvalidDataException("Windows에서 안전하게 사용할 수 없는 경로입니다.\n"+relative);
            }
            return relative;
        }
        public static string SafePath(string root,string relative) {
            string prefix=Path.GetFullPath(root).TrimEnd('\\')+"\\";
            string full=Path.GetFullPath(Path.Combine(prefix,Validate(relative)));
            if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("잘못된 경로입니다.");
            return full;
        }
        internal static void NoLink(string file) {
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) throw new IOException("연결된 파일이나 폴더는 지원하지 않습니다.\n"+file);
        }
        internal static void CheckParents(string dir) {
            for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent) NoLink(d.FullName);
        }
        // Preserve the Internet/restricted zone on files extracted from downloaded archives.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name,uint access,int share,IntPtr attrs,int mode,int flags,IntPtr template);
        internal static string ReadZone(string file) {
            using(var h=CreateFile(file+":Zone.Identifier",0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero)) {
                if(h.IsInvalid) return null;
                using(var r=new StreamReader(new FileStream(h,FileAccess.Read))) {
                    char[] b=new char[4096]; string data=new string(b,0,r.ReadBlock(b,0,b.Length));
                    var match=Regex.Match(data,@"(?im)^\s*ZoneId\s*=\s*([34])");
                    return match.Success ? match.Groups[1].Value : null;
                }
            }
        }
        internal static void Mark(string file,string zone) {
            using(var h=CreateFile(file+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,0,IntPtr.Zero)) {
                if(h.IsInvalid) throw new IOException("이 위치에 다운로드 출처 표시를 보존할 수 없습니다. NTFS 폴더를 선택해 주세요.");
                using(var w=new StreamWriter(new FileStream(h,FileAccess.Write))) w.Write("[ZoneTransfer]\r\nZoneId="+zone+"\r\n");
            }
        }
        static int[] Codes(string file) {
            if(Volumes.First(file)) return new[]{7};
            switch(Path.GetExtension(file).ToLowerInvariant()) {
                case ".7z":return new[]{7};
                case ".rar":return new[]{204,3};
                case ".tar":return new[]{238};
                case ".gz":case ".tgz":return new[]{239};
                case ".xz":return new[]{12};
                case ".bz2":return new[]{2};
                case ".cab":return new[]{8};
                case ".iso":return new[]{231};
                case ".zip":case ".jar":case ".epub":case ".apk":case ".zipx":return new[]{1};
                default:return new[]{1,7,204,3,238,239,12,2,8,231};
            }
        }
        public static bool Known(string file) { return StreamType(file)!=0 || Codes(file).Length<=2; }
        static object Field(IReader reader,uint id,uint field) {
            Prop value; reader.Property(id,field,out value); return value.Take();
        }
        Entry ReadEntry(IReader r,uint id) {
            string name=(string)Field(r,id,3);
            if(String.IsNullOrEmpty(name)) {
                name=Path.GetFileNameWithoutExtension(DisplayPath);
                if(Path.GetExtension(DisplayPath).ToLowerInvariant()==".tgz") name+=".tar";
            }
            bool folder=(bool?)Field(r,id,6)??false;
            name=name.Replace('/','\\');
            if(folder) name=name.TrimEnd('\\');
            if(Field(r,id,54)!=null || Field(r,id,90)!=null || (bool?)Field(r,id,63)==true ||
               (((long?)Field(r,id,9)??0)&1024)!=0 || (((long?)Field(r,id,53)??0)&0xF000)==0xA000)
                throw new InvalidDataException("링크 또는 대체 데이터 스트림은 지원하지 않습니다.\n"+name);
            return new Entry { Id=id,Relative=Validate(name),Folder=folder,Crc=unchecked((uint)((long?)Field(r,id,19)??0)),Size=(long?)Field(r,id,7)??-1,
                Packed=(long?)Field(r,id,8)??-1,Encrypted=(bool?)Field(r,id,15)??false,
                Modified=(DateTime?)Field(r,id,12)??default(DateTime) };
        }
        void WithReader(Job job,Action<IReader> action) {
            using(Stream f=embedded!=null?(Stream)new MemoryStream(embedded,false):Volumes.First(FileName)?(Stream)new Volumes(FileName,0,job.Token):File.OpenRead(FileName))
            using(var input=new Input(f,job.Token)) {
                if(embedded==null && format!=0 && (Length!=f.Length || stamp!=File.GetLastWriteTimeUtc(FileName))) throw new IOException("압축 파일이 바뀌었습니다. 다시 열어 주세요.");
                if(format==0 && f is FileStream)sourceIdentity=FileIdentity.Read(((FileStream)f).SafeFileHandle);
                var set=f as Volumes;
                if(set!=null) {
                    if(volumes!=null && !volumes.SequenceEqual(set.Stamps)) throw new IOException("분할 파일이 바뀌었습니다. 다시 열어 주세요.");
                    volumes=set.Stamps;
                }
                Length=f.Length; stamp=File.GetLastWriteTimeUtc(FileName);
                imageStart=0;imageKind=null;
                int payload=0;
                int[] candidates=format==0?Codes(DisplayPath):new[]{format};
                if(f is FileStream && (candidates[0]==1 || candidates[0]==7)) {
                    string kind;
                    long end=ImageEnd(f,job.Token,out kind);
                    if(end>0)payload=PayloadFormat(f,end);
                    if(payload!=0){imageStart=end;imageKind=kind;}
                }
                foreach(int code in candidates) {
                    if(payload!=0 && code!=payload)continue;
                    var r=Native.New<IReader>(code);
                    try {
                        if(code==1 && Names!=null && Names.Effective!=0) {
                            ((IOptions)r).Set(new[]{"cp"},new[]{Prop.Number(Names.Effective)},1);
                        }
                        input.Start=imageStart;
                        f.Position=imageStart;
                        var cb=new Opening{Token=job.Token,Secret=job.Secret};
                        int hr=r.Open(input,IntPtr.Zero,cb);
                        job.Token.ThrowIfCancellationRequested();
                        if(hr!=0 && cb.Asked) throw new NeedPassword();
                        if(hr!=0) continue;
                        if(set!=null) {
                            Prop size; r.ArchiveProperty(44,out size);
                            if(((long?)size.Take()??f.Length)!=f.Length) throw new InvalidDataException("분할 파일이 누락되었거나 크기가 맞지 않습니다.");
                        }
                        Prop flags; r.ArchiveProperty(71,out flags);
                        if(((long?)flags.Take()??0)!=0) {
                            if(cb.Asked) throw new NeedPassword();
                            throw new InvalidDataException("압축 파일 헤더가 손상되었거나 일부 파일이 없습니다.");
                        }
                        format=code; protectedHeader|=cb.Asked; action(r); job.Asked|=cb.Asked; return;
                    } finally { r.Close(); Marshal.FinalReleaseComObject(r); }
                }
                throw new InvalidDataException("파일을 열 수 없습니다. 압축 형식과 파일 손상 여부를 확인해 주세요.");
            }
        }
        public static Archive Open(string file,Job job,int codePage=0) {
            var a=new Archive(file);
            if(Path.GetExtension(file).Equals(".zip",StringComparison.OrdinalIgnoreCase))a.Names=new ZipNames(codePage);
            a.Codec=StreamType(file);
            if(a.Codec!=0) {
                if(!RustZip.Available)throw new IOException("moazip-core.exe가 필요합니다.");
                job.Route=Storage.Route(new[]{a.FileName},null);
                if(job.Meter!=null)job.Meter.Describe(FormatName(a.FileName),false);
            }
            if((a.Names!=null || a.Codec!=0) && RustZip.Available) {
                using(var guard=File.OpenRead(a.FileName)) {
                    a.sourceIdentity=FileIdentity.Read(guard.SafeFileHandle);
                    a.stamp=File.GetLastWriteTimeUtc(a.FileName);
                    a.Length=guard.Length;
                    // An image-prefixed ZIP needs the native reader's verified image boundary.
                    if((a.Codec!=0 || guard.ReadByte()=='P') && RustZip.List(a.FileName,a.Items,job,a.Names,a.Codec)) {
                        a.UsesRust=true;
                        return a;
                    }
                    // Only the worker's explicit "unsupported" status permits a fallback.
                    a.Items.Clear();
                }
            }
            a.WithReader(job,delegate(IReader r){
                uint n; r.Count(out n);
                for(uint i=0;i<n;i++) {
                    job.Token.ThrowIfCancellationRequested();
                    a.Items.Add(a.ReadEntry(r,i));
                }
            });
            return a;
        }
        internal Archive OpenInside(Entry entry,byte[] bytes,Job job) {
            var inner=new Archive(FileName){embedded=bytes,InnerName=entry.Name};
            inner.WithReader(job,r=>{
                uint count;r.Count(out count);
                if(count>100000)throw new InvalidDataException("내부 압축 파일의 항목이 10만 개를 넘습니다. 먼저 선택 풀기를 이용하세요.");
                for(uint i=0;i<count;i++){
                    job.Token.ThrowIfCancellationRequested();
                    inner.Items.Add(inner.ReadEntry(r,i));
                }
            });
            return inner;
        }
        internal byte[] PreviewBytes(Entry entry,Job job) {
            if(entry.Folder || entry.Size<0 || entry.Size>64*1024*1024 || entry.Id>=Items.Count || Items[(int)entry.Id]!=entry)
                throw new InvalidDataException("미리볼 수 없는 항목입니다. 선택 풀기를 이용하세요.");
            job.Token.ThrowIfCancellationRequested();
            job.Route=Storage.Route(new[]{FileName},null);
            byte[] bytes=new byte[(int)entry.Size];
            using(var output=new MemoryStream(bytes)) {
                if(UsesRust) {
                    using(var guard=File.OpenRead(FileName)) {
                        if(guard.Length!=Length || stamp!=File.GetLastWriteTimeUtc(FileName))
                            throw new IOException("압축 파일이 바뀌었습니다. 다시 열어 주세요.");
                        RustZip.Extract(FileName,null,new List<Entry>{entry},job,Names==null?0:Names.Effective,Codec,output);
                        if(output.Position!=entry.Size)throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                    }
                } else WithReader(job,r=>{
                    uint count;r.Count(out count);
                    if(count!=Items.Count)throw new IOException("압축 파일이 바뀌었습니다.");
                    var ids=new[]{entry.Id};
                    using(var op=new Unpacking{Preview=output,Token=job.Token,Secret=job.Secret,Items=Items,Wanted=new HashSet<uint>(ids)}) {
                        int hr=r.Extract(ids,1,0,op);
                        op.Check(hr,"미리보기 데이터를 읽지 못했습니다.");
                        job.Asked|=op.Asked;
                        if(op.Done!=1 || op.PreviewSize!=entry.Size)throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                    }
                });
            }
            job.Token.ThrowIfCancellationRequested();
            return bytes;
        }
        internal bool SameFile(Archive other) {
            return other.FileName==FileName && other.Length==Length && other.stamp==stamp && other.Items.Count==Items.Count;
        }
        public uint[] Expand(IEnumerable<Entry> selection) {
            if(selection==null) return Items.Select(x=>x.Id).ToArray();
            var ids=new HashSet<uint>();
            var dirs=new HashSet<string>(StringComparer.Ordinal);
            foreach(var e in selection) {
                if(!e.ImplicitFolder)ids.Add(e.Id);
                if(e.Folder)dirs.Add(e.Relative);
            }
            if(dirs.Count>0) foreach(var e in Items)
                for(string d=e.Parent;!String.IsNullOrEmpty(d);d=Path.GetDirectoryName(d))
                    if(dirs.Contains(d)){ids.Add(e.Id);break;}
            return ids.OrderBy(x=>x).ToArray();
        }
        public static string Unique(string path,bool folder) {
            string stem=folder?path:Path.Combine(Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path));
            string ext=folder?"":Path.GetExtension(path);
            string result=path;
            for(int i=2;Directory.Exists(result)||File.Exists(result);i++) result=stem+" ("+i+")"+ext;
            return result;
        }
        internal static string FolderName(string path) {
            string name=Stem(Volumes.First(path)?Path.ChangeExtension(path,null):path).TrimEnd(' ','.');
            return name.Length==0?"압축 해제":Validate(name);
        }
        internal string ExtractBeside(ExtractMode mode,Job job) {
            return ExtractInto(Path.GetDirectoryName(FileName),mode,job);
        }
        internal string ExtractInto(string directory,ExtractMode mode,Job job) {
            return Extract(SafePath(directory,FolderName(DisplayPath)),null,job,mode);
        }
        // A null target runs the codec's integrity test without writing output.
        public string Extract(string target,uint[] ids,Job job) {
            return Extract(target,ids,job,ExtractMode.Folder);
        }
        internal string Extract(string target,uint[] ids,Job job,ExtractMode mode,string[] dragRoots=null,bool launch=false,IReader verifiedReader=null) {
            if(dragRoots!=null && (mode!=ExtractMode.Here || target==null || dragRoots.Length==0))
                throw new ArgumentException("끌어 놓은 위치와 항목을 확인하세요.");
            if(ids==null) ids=Expand(null);
            if(ids.Length==0 && target!=null) throw new IOException("풀 항목이 없습니다.");
            string stage=null;
            try {
                if(target!=null) {
                    target=Path.GetFullPath(target);
                    // For a drag the target is already the exact directory, including drive roots.
                    string parent=dragRoots==null?Path.GetDirectoryName(target):target;
                    if(!Directory.Exists(parent)) throw new DirectoryNotFoundException("저장할 폴더를 확인해 주세요.");
                    if(dragRoots==null)Validate(Path.GetFileName(target));
                    CheckParents(parent);
                    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long bytes=0;
                    foreach(uint i in ids) {
                        var e=Items[(int)i];
                        if(!seen.Add(e.Relative)) throw new IOException("같은 경로가 두 번 있습니다. 항목을 따로 선택해 주세요.\n"+e.Relative);
                        bytes=checked(bytes+Math.Max(e.Size,0));
                    }
                    if(!parent.StartsWith(@"\\") && new DriveInfo(Path.GetPathRoot(parent)).AvailableFreeSpace<bytes)
                        throw new IOException("압축을 풀 디스크 공간이 부족합니다.");
                    if(launch) {
                        if(!CreateDirectory(target,IntPtr.Zero))throw new IOException("임시 폴더를 만들 수 없습니다.");
                        stage=target;
                    } else {
                        stage=Path.Combine(parent,".moa-"+Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(stage);
                    }
                }
                job.Route=Storage.Route(new[]{FileName},target);
                if(job.Meter!=null){
                    long original=0;
                    foreach(var item in Items){
                        if(item.Folder)continue;
                        if(item.Size<0 || item.Size>long.MaxValue-original){original=0;break;}
                        original+=item.Size;
                    }
                    job.Meter.Describe(FormatName(DisplayPath),false,original,Length);
                }
                if(UsesRust && verifiedReader==null) {
                    using(var guard=File.OpenRead(FileName)) {
                        if(guard.Length!=Length || stamp!=File.GetLastWriteTimeUtc(FileName))
                            throw new IOException("압축 파일이 바뀌었습니다. 다시 열어 주세요.");
                        RustZip.Extract(FileName,stage,ids.Select(i=>Items[(int)i]).ToList(),job,Names==null?0:Names.Effective,Codec,launch:launch);
                    }
                } else {
                    Action<IReader> unpack=delegate(IReader r){
                        uint n; r.Count(out n);
                        if(n!=Items.Count) throw new IOException("압축 파일이 바뀌었습니다.");
                        if(launch)CheckLaunchEntries(r,job);
                        if(job.Meter!=null)job.Meter.Begin(job.Route,0,ids.Length,"7-Zip",job.Settings.Mode);
                        using(var op=new Unpacking{Root=stage,Meter=job.Meter,Token=job.Token,Report=job.Report,Secret=job.Secret,Items=Items,
                            Wanted=new HashSet<uint>(ids),Zone=target==null || launch?null:ReadZone(FileName)}) {
                            int hr=r.Extract(ids,(uint)ids.Length,target==null?1:0,op);
                            op.Check(hr,"처리할 수 없습니다. 비밀번호 또는 파일 상태를 확인해 주세요.");
                            job.Asked|=op.Asked;
                            if(op.Done!=ids.Length) throw new InvalidDataException("처리되지 않은 항목이 있습니다.");
                        }
                    };
                    if(verifiedReader==null)WithReader(job,unpack);
                    else unpack(verifiedReader);
                }
                job.Token.ThrowIfCancellationRequested();
                if(job.Meter!=null)job.Meter.Finish();
                if(target==null) return null;
                // Transfer ownership of the private staging directory. Never merge or publish it.
                if(launch) {stage=null;return target;}
                using(var guard=File.OpenRead(FileName))
                    return job.Output.Publish(ref stage,target,FileName,mode,job.Token,dragRoots);
            } finally { if(stage!=null && Directory.Exists(stage)) Directory.Delete(stage,true); }
        }

        // Directory enumeration supplies attributes, length and write time in one pass.
        static void Collect(FileSystemInfo file,string rel,List<Entry> items,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if((file.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("연결된 파일이나 폴더는 지원하지 않습니다.\n"+file.FullName);
            var directory=file as DirectoryInfo;
            items.Add(new Entry{Source=file.FullName,Relative=Validate(rel),Folder=directory!=null,
                Size=directory==null?((FileInfo)file).Length:0,Modified=file.LastWriteTime});
            if(directory!=null) foreach(var child in directory.EnumerateFileSystemInfos())
                Collect(child,Path.Combine(rel,child.Name),items,ct);
        }
        public static void Create(IEnumerable<string> paths,string dest,int level,Job job,long split=0) {
            CreateCore(paths,dest,level,job,split,null);
        }
        static void CreateCore(IEnumerable<string> paths,string dest,int level,Job job,long split,Action<List<Entry>> inspect) {
            dest=Path.GetFullPath(dest);
            int code=Codes(dest)[0];
            int codec=StreamType(dest);
            if(codec==0 && !new[]{".zip",".7z",".tar"}.Contains(Path.GetExtension(dest).ToLowerInvariant())) throw new IOException("지원하지 않는 압축 형식입니다.");
            if(codec!=0 && !RustZip.Available)throw new IOException("moazip-core.exe가 필요합니다.");
            if(File.Exists(dest)||Directory.Exists(dest)) throw new IOException("같은 이름의 파일이 있습니다. 새 이름을 선택해 주세요.");
            if(split>0) {
                if(code!=7) throw new IOException("분할 압축은 7Z 형식에서만 가능합니다.");
                if(Directory.EnumerateFiles(Path.GetDirectoryName(dest),Path.GetFileName(dest)+".*").Any(f=>Regex.IsMatch(f,@"\.[0-9]{3,}$")))
                    throw new IOException("같은 이름의 분할 파일이 있습니다. 다른 이름을 선택해 주세요.");
            }
            bool password=!String.IsNullOrEmpty(job.Secret);
            if(code==238 && password) throw new IOException("TAR는 비밀번호를 지원하지 않습니다.");
            if(codec!=0 && password)throw new IOException("Zstandard와 LZ4는 비밀번호를 지원하지 않습니다.");
            if(codec==1 || codec==2)Validate(Path.GetFileNameWithoutExtension(dest));
            if(codec!=0 && level!=1 && level!=5 && level!=9)throw new IOException("압축 수준을 다시 선택해 주세요.");
            if(password && code==1 && job.Secret.Any(c=>c<32 || c>126)) throw new IOException("ZIP 비밀번호는 영문, 숫자, 기호를 사용해 주세요. 한글 비밀번호는 7Z에서 쓸 수 있습니다.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries=new List<Entry>();
            var sources=new List<string>();
            foreach(string p in paths) {
                string file=Path.GetFullPath(p).TrimEnd('\\');
                string name=Path.GetFileName(file);
                if(!names.Add(name)) throw new IOException("같은 이름의 항목이 있습니다.\n"+name);
                sources.Add(file);
                Collect(Directory.Exists(file)?(FileSystemInfo)new DirectoryInfo(file):new FileInfo(file),Validate(name),entries,job.Token);
            }
            if(entries.Count==0) throw new IOException("압축할 파일을 추가해 주세요.");
            if(inspect!=null)inspect(entries);
            job.Route=Storage.Route(sources,dest);
            if(job.Meter!=null)job.Meter.Describe(FormatName(dest)+(split>0?" 분할":"")+"   ·   "+(code==238?"저장만":LevelName(level)),true);
            string temp=Path.Combine(Path.GetDirectoryName(dest),".moa-"+Guid.NewGuid().ToString("N"));
            if(codec!=0 && codec<4 && (entries.Count!=1 || entries[0].Folder))
                throw new IOException("여러 파일이나 폴더는 .tar.zst 또는 .tar.lz4로 저장해 주세요.");
            if((codec!=0 || code==1) && !password && RustZip.Available) {
                try {
                    RustZip.Create(temp,entries,level,job,codec);
                    job.Token.ThrowIfCancellationRequested();
                    File.Move(temp,dest);
                    return;
                } finally { if(File.Exists(temp)) File.Delete(temp); }
            }
            var arc=Native.New<IWriter>(code);
            try {
                if(code!=238) {
                    // Constrain native codec memory separately from Rust's batch budget.
                    int cap=code==1?Math.Min(6,entries.Count(e=>!e.Folder)):2;
                    int threads=job.Configure(cap,false,entries.Count,"7-Zip").Threads;
                    var opts=new Dictionary<string,Prop>{{"x",Prop.Number(level)},{"mt",Prop.Number(threads)}};
                    if(code==1) opts["cu"]=Prop.Bool(true);
                    if(password && code==1) opts["em"]=Prop.Text("AES256");
                    if(password && code==7) opts["he"]=Prop.Bool(true);
                    try { ((IOptions)arc).Set(opts.Keys.ToArray(),opts.Values.ToArray(),(uint)opts.Count); }
                    finally { foreach(var v in opts.Values) v.Clear(); }
                }
                else if(job.Meter!=null)job.Meter.Begin(job.Route,0,entries.Count,"7-Zip",job.Settings.Mode);
                Volumes parts=null;
                if(split>0) {
                    Directory.CreateDirectory(temp);
                    parts=new Volumes(Path.Combine(temp,"data"),split,job.Token);
                }
                using(var output=new Output(parts!=null?(Stream)parts:new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None),job.Token))
                using(var op=new Packing{Meter=job.Meter,Token=job.Token,Secret=job.Secret,Report=job.Report,Items=entries}) {
                    output.OnPosition=op.TrackOutput;
                    int hr=arc.Update(output,(uint)entries.Count,op);
                    op.Check(hr,"압축할 수 없습니다. 파일 접근 권한과 여유 공간을 확인해 주세요.");
                    if(job.Meter!=null)job.Meter.Packed(entries.Sum(e=>e.Size),output.Length);
                }
                job.Token.ThrowIfCancellationRequested();
                if(job.Meter!=null)job.Meter.Finish();
                if(parts==null) File.Move(temp,dest);
                else parts.Publish(dest,job.Token);
            } finally {
                Marshal.FinalReleaseComObject(arc);
                if(File.Exists(temp)) File.Delete(temp);
                if(split>0 && Directory.Exists(temp)) Directory.Delete(temp,true);
            }
        }
    }
}

