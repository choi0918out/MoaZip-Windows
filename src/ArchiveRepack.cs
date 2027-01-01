using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace Moa {
    internal sealed class RepackLayout {
        internal long Prefix,Tail;
        internal string Image;
        internal bool Extra {get{return Prefix!=0 || Tail!=0;}}
    }

    public partial class Archive {
        const string SecretLimit="암호 보호를 유지하기 위해 파일 이름이나 내용이 암호화된 압축 파일은 변경할 수 없습니다.";
        const string SpecialLimit="분할 파일이나 특수 압축 파일은 변경할 수 없습니다.";
        internal string RepackLimit {
            get {
                if(embedded!=null)return "내부 압축 파일은 먼저 밖으로 꺼낸 뒤 다시 열어 주세요.";
                if(Volumes.First(FileName))return SpecialLimit;
                if(format==7 && imageKind!=null)return "이미지가 붙은 7Z는 다시 압축할 수 없습니다.";
                if(!new[]{".zip",".7z",".rar",".tar"}.Contains(Path.GetExtension(FileName).ToLowerInvariant()))
                    return "다시 압축은 일반 ZIP, 7Z, RAR, TAR 파일에서 사용할 수 있습니다.";
                if(protectedHeader || Items.Any(x=>x.Encrypted))return SecretLimit;
                if(Items.Count==0)return "다시 압축할 항목이 없습니다.";
                if(Items.Any(x=>!x.Folder && x.Size<0))return "원본 크기를 확인할 수 없는 항목이 있습니다.";
                return "";
            }
        }
        internal string RepackTarget(string dest) {
            string path=Path.GetFullPath(dest);
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext!=".zip" && ext!=".7z")throw new IOException("새 파일 형식은 7Z 또는 ZIP을 선택해 주세요.");
            Validate(Path.GetFileName(path));
            string parent=Path.GetDirectoryName(path);
            if(!Directory.Exists(parent))throw new DirectoryNotFoundException("저장할 폴더를 확인해 주세요.");
            CheckParents(parent);
            if(String.Equals(path,FileName,StringComparison.OrdinalIgnoreCase) || File.Exists(path) || Directory.Exists(path))
                throw new IOException("원본이나 기존 파일을 덮어쓸 수 없습니다. 새 이름을 선택해 주세요.");
            return path;
        }

        static object ArchiveField(IReader reader,uint id) {
            Prop value;reader.ArchiveProperty(id,out value);return value.Take();
        }
        static bool Signature(Stream file,long offset,params byte[] signature) {
            file.Position=offset;
            foreach(byte b in signature)if(file.ReadByte()!=b)return false;
            return true;
        }
        // The ZIP handler defines the base and physical extent. Never search image bytes for "PK".
        RepackLayout ReadRepackLayout(IReader r,Stream file,bool coverOnly=false) {
            if(protectedHeader && !coverOnly)throw new IOException(SecretLimit);
            long offset=checked(imageStart+((long?)ArchiveField(r,36)??0));
            long size=(long?)ArchiveField(r,44)??(format==1 || coverOnly?-1:Length);
            if((bool?)ArchiveField(r,35)==true || ((long?)ArchiveField(r,39)??1)>1 ||
                ((long?)ArchiveField(r,72)??0)!=0 || ((long?)ArchiveField(r,88)??0)!=0 ||
                offset<0 || size<=0 || size>Length-offset)
                throw new InvalidDataException(SpecialLimit);
            var layout=new RepackLayout{Prefix=offset,Tail=Length-offset-size};
            if(coverOnly) {
                if(layout.Tail!=0 || offset!=imageStart || PayloadFormat(file,offset)!=format)
                    throw new InvalidDataException("분할 파일이나 앞뒤에 알 수 없는 데이터가 있는 압축 파일은 지원하지 않습니다.");
                layout.Image=imageKind;
                return layout;
            }
            if(!layout.Extra)return layout;
            string extension=Path.GetExtension(FileName).ToLowerInvariant();
            if(format!=1 || (extension!=".zip" && (imageKind==null || CoverSource.ImageKind(extension)!=imageKind)) ||
                !ZipStart(file,offset) ||
                (offset!=0 && (Signature(file,0,0x50,0x4b,7,8) || Signature(file,0,0x50,0x4b,3,4))) ||
                (layout.Tail!=0 && Signature(file,offset+size,0x50,0x4b,3,4)))
                throw new InvalidDataException(SpecialLimit);
            if(offset==imageStart)layout.Image=imageKind;
            return layout;
        }
        Archive RepackReader() {
            return new Archive(FileName){format=UsesRust?1:format,Names=Names,Length=Length,stamp=stamp};
        }
        internal RepackLayout InspectRepack(Job job) {
            string limit=RepackLimit;
            if(limit!="")throw new IOException(limit);
            if(Names==null)return new RepackLayout();
            var source=RepackReader();
            RepackLayout layout=null;
            using(var file=File.OpenRead(FileName))
                source.WithReader(job,r=>layout=source.ReadRepackLayout(r,file));
            return layout;
        }
        // Inspect volume and special record flags even when the ZIP listing came from Rust.
        void CheckRepackSource(IReader r,Job job,bool preserveEncryption=false) {
            uint count;r.Count(out count);
            if(count!=Items.Count)throw new InvalidDataException(SpecialLimit);
            for(uint i=0;i<count;i++) {
                job.Token.ThrowIfCancellationRequested();
                Entry item=Items[(int)i],current=ReadEntry(r,i);
                if(current.Encrypted && !preserveEncryption)throw new IOException(SecretLimit);
                long kind=((long?)Field(r,i,53)??0)&0xF000;
                if((bool?)Field(r,i,16)==true || (bool?)Field(r,i,17)==true || (bool?)Field(r,i,21)==true ||
                    Field(r,i,95)!=null || (kind!=0 && kind!=(item.Folder?0x4000:0x8000)) ||
                    String.IsNullOrEmpty((string)Field(r,i,3)))throw new InvalidDataException(SpecialLimit);
                if(item.Id!=i || item.Relative!=current.Relative || item.Folder!=current.Folder || item.Encrypted!=current.Encrypted ||
                    (item.Folder?item.Size>0 || current.Size>0:item.Size!=current.Size || item.Crc!=current.Crc) ||
                    (Names!=null && item.Packed!=current.Packed))
                    throw new InvalidDataException("원본의 항목 정보를 다시 확인할 수 없습니다.\n"+item.Relative);
            }
        }
        static void CopyBytes(Stream input,Stream output,long length,CancellationToken token,long offset=0,Action<long> progress=null) {
            var buffer=new byte[131072];
            input.Position=offset;
            while(length>0) {
                token.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,(int)Math.Min(length,buffer.Length));
                if(n==0)throw new EndOfStreamException();
                output.Write(buffer,0,n);
                length-=n;
                if(progress!=null)progress(input.Position-offset);
            }
        }
        static void VerifyImage(Stream original,Stream result,long length,CancellationToken token) {
            original.Position=result.Position=0;
            VerifyBytes(original,result,length,token,"다시 붙인 이미지가 원본과 다릅니다.");
        }
        static void VerifyBytes(Stream original,Stream result,long length,CancellationToken token,string error,Action<long> progress=null) {
            long start=original.Position;
            var a=new byte[131072];
            var b=new byte[a.Length];
            while(length>0) {
                token.ThrowIfCancellationRequested();
                int n=original.Read(a,0,(int)Math.Min(length,a.Length));
                if(n==0 || result.Read(b,0,n)!=n)throw new EndOfStreamException();
                for(int i=0;i<n;i++)if(a[i]!=b[i])throw new InvalidDataException(error);
                length-=n;
                if(progress!=null)progress(original.Position-start);
            }
        }
        // Include directories implied by paths. A file cannot also serve as a parent.
        Dictionary<string,Entry> RepackTree(CancellationToken token) {
            var tree=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in Items) {
                token.ThrowIfCancellationRequested();
                if(tree.ContainsKey(Validate(item.Relative)))throw new InvalidDataException("중복된 경로입니다.\n"+item.Relative);
                tree.Add(item.Relative,item);
            }
            foreach(var item in Items) {
                token.ThrowIfCancellationRequested();
                for(string d=item.Parent;!String.IsNullOrEmpty(d);d=Path.GetDirectoryName(d)) {
                    Entry found;
                    if(tree.TryGetValue(d,out found)) {
                        if(!found.Folder || found.Relative!=d)throw new InvalidDataException("파일과 폴더 또는 대소문자가 겹치는 경로입니다.\n"+d);
                        break;
                    }
                    tree.Add(d,new Entry{Relative=d,Folder=true});
                }
            }
            return tree;
        }
        static Dictionary<string,byte[]> HashFiles(string root,Dictionary<string,Entry> tree,Job job) {
            var hashes=new Dictionary<string,byte[]>(StringComparer.Ordinal);
            var buffer=new byte[131072];
            long total=tree.Values.Where(x=>!x.Folder).Sum(x=>x.Size),done=0;
            int count=0;
            if(job.Meter!=null) {
                job.Meter.Describe("원본 내용 확인",false);
                job.Meter.Begin(Storage.Route(new[]{root??tree.Values.First().Source},null),1,tree.Count,"SHA-256",job.Settings.Mode);
            }
            using(var sha=SHA256.Create())foreach(var item in tree.Values) {
                job.Token.ThrowIfCancellationRequested();
                string path=root==null?item.Source:SafePath(root,item.Relative);
                NoLink(path);
                if(item.Folder!=Directory.Exists(path))throw new InvalidDataException("항목 종류가 다릅니다.\n"+item.Relative);
                if(!item.Folder)using(var file=File.OpenRead(path)) {
                    if(file.Length!=item.Size)throw new InvalidDataException("파일 크기가 다릅니다.\n"+item.Relative);
                    int n;
                    while((n=file.Read(buffer,0,buffer.Length))!=0) {
                        job.Token.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer,0,n,null,0);
                        done+=n;
                        job.Record(done,total,item.Relative,count);
                    }
                    sha.TransformFinalBlock(buffer,0,0);
                    hashes.Add(item.Relative,sha.Hash);
                    sha.Initialize();
                }
                job.Record(done,total,item.Relative,++count);
            }
            return hashes;
        }
        void VerifyRepack(Dictionary<string,Entry> tree,Dictionary<string,byte[]> hashes,Job job,Stream locked,long prefix) {
            bool encrypted=!String.IsNullOrEmpty(job.Secret);
            if(Items.Count!=tree.Count)throw new InvalidDataException("새 압축 파일의 항목 수가 다릅니다.");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in Items) {
                job.Token.ThrowIfCancellationRequested();
                Entry expected;
                if(!tree.TryGetValue(item.Relative,out expected) || item.Relative!=expected.Relative || !seen.Add(item.Relative) ||
                   (!item.Folder && item.Size>0 && item.Encrypted!=encrypted) || item.Folder!=expected.Folder || (!item.Folder && item.Size!=expected.Size))
                    throw new InvalidDataException("압축한 경로, 크기 또는 암호 설정이 다릅니다.\n"+item.Relative);
            }
            if(job.Meter!=null) {
                job.Meter.Describe(FormatName(FileName)+" 내용 확인",false,Items.Where(x=>!x.Folder).Sum(x=>x.Size),Length);
                job.Meter.Begin(Storage.Route(new[]{FileName},null),0,Items.Count,"7-Zip · SHA-256",job.Settings.Mode);
            }
            // Read item bytes straight into the digest. No second unpacked copy.
            WithReader(job,r=>{
                uint count;r.Count(out count);
                if(count!=Items.Count)throw new InvalidDataException("새 압축 파일의 목록을 확인할 수 없습니다.");
                if(format==1 || prefix!=0) {
                    var layout=ReadRepackLayout(r,locked,prefix!=0);
                    if(layout.Prefix!=prefix || layout.Tail!=0)
                        throw new InvalidDataException("새 압축 파일의 시작 위치 또는 크기가 다릅니다.");
                    if(!encrypted)CheckRepackSource(r,job);
                }
                StreamHashes(r,hashes,job,false);
            });
            if(job.Meter!=null)job.Meter.Finish();
        }
        void StreamHashes(IReader reader,Dictionary<string,byte[]> hashes,Job job,bool collect) {
            if(Items.Count!=0)using(var verify=new RepackVerifier{Secret=job.Secret,Token=job.Token,Meter=job.Meter,
                Report=job.Report,Items=Items,Hashes=hashes,Collect=collect}) {
                int hr=reader.Extract(Expand(null),(uint)Items.Count,0,verify);
                verify.Check(hr,"압축 파일의 무결성 검사에 실패했습니다.");
                if(verify.Completed!=Items.Count)throw new InvalidDataException("검사하지 못한 항목이 있습니다.");
            }
            if(!collect && hashes.Count!=0)throw new InvalidDataException("검사하지 못한 파일이 있습니다.");
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectory(string path,IntPtr security);
        internal long Repack(string dest,int level,Job job,Action<int> phase=null,bool keepImage=true,RepackLayout expected=null) {
            job.Token.ThrowIfCancellationRequested();
            string limit=RepackLimit;
            if(limit!="")throw new IOException(limit);
            if(level!=0 && level!=1 && level!=5 && level!=9)throw new ArgumentException("압축 수준을 확인해 주세요.");
            dest=RepackTarget(dest);
            CheckParents(Path.GetDirectoryName(FileName));NoLink(FileName);
            string parent=Path.GetDirectoryName(dest);
            string tempRoot=Path.GetTempPath();
            CheckParents(tempRoot);
            string id=Guid.NewGuid().ToString("N");
            string work=Path.Combine(tempRoot,".moa-repack-"+id);
            string output=Path.Combine(parent,".moa-"+id+Path.GetExtension(dest));
            bool created=false,staged=false;
            Action<int> step=n=>{
                job.Token.ThrowIfCancellationRequested();
                if(phase!=null)phase(n);
                job.Token.ThrowIfCancellationRequested();
            };
            var task=new Job{Settings=job.Settings,Token=job.Token,Meter=job.Meter,Report=job.Report};
            using(var guard=File.OpenRead(FileName))try {
                if(guard.Length!=Length || File.GetLastWriteTimeUtc(FileName)!=stamp)throw new IOException("원본이 변경되었습니다. 다시 열어 주세요.");
                string zone=ReadZone(FileName);
                var tree=RepackTree(task.Token);
                var source=RepackReader();
                long prefix=0;
                string root=null;
                source.WithReader(task,r=>{
                    var layout=source.ReadRepackLayout(r,guard);
                    if((expected!=null && (layout.Image!=expected.Image || layout.Prefix!=expected.Prefix || layout.Tail!=expected.Tail)) ||
                       (layout.Image!=null && !sourceIdentity.Same(guard.SafeFileHandle)))
                        throw new IOException("원본이 변경되었습니다. 다시 열어 주세요.");
                    if(keepImage && layout.Image!=null) {
                        if(!dest.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
                            throw new IOException("이미지를 다시 붙이려면 ZIP 형식을 선택해 주세요.");
                        prefix=layout.Prefix;
                    }
                    CheckRepackSource(r,task);
                    if(!CreateDirectory(work,IntPtr.Zero))throw new IOException("임시 작업 폴더를 만들 수 없습니다.");
                    staged=true;
                    step(1);
                    // Use the exact reader that established the ZIP boundaries and validated its entries.
                    if(layout.Extra)root=Extract(Path.Combine(work,"data"),null,task,ExtractMode.Folder,verifiedReader:r);
                });
                if(root==null)root=Extract(Path.Combine(work,"data"),null,task);
                step(2);
                var hashes=HashFiles(root,tree,task);
                step(3);
                string compressed=prefix==0?output:Path.Combine(work,"data.zip");
                Create(Directory.EnumerateFileSystemEntries(root),compressed,level,task);
                if(prefix==0)created=true;
                else {
                    NoLink(compressed);
                    using(var zip=File.OpenRead(compressed))
                    using(var combined=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        created=true;
                        CopyBytes(guard,combined,prefix,task.Token);
                        CopyBytes(zip,combined,zip.Length,task.Token);
                    }
                }
                Directory.Delete(work,true);staged=false;
                step(4);
                NoLink(output);
                if(zone!=null)Mark(output,zone);
                long length;
                using(var locked=File.OpenRead(output)) {
                    if(prefix!=0)VerifyImage(guard,locked,prefix,task.Token);
                    var result=Open(output,task);
                    result.VerifyRepack(tree,hashes,task,locked,prefix);
                    length=locked.Length;
                    RepackTarget(dest);
                }
                task.Token.ThrowIfCancellationRequested();
                File.Move(output,dest);
                created=false;
                return length;
            } catch(NeedPassword) {throw new IOException(SecretLimit);}
            finally {
                try {if(created)File.Delete(output);}
                finally {if(staged && Directory.Exists(work))Directory.Delete(work,true);}
            }
        }
    }

    [ClassInterface(ClassInterfaceType.None)]
    public sealed class RepackVerifier : Job,IExtract,IWrite,IDisposable {
        internal List<Entry> Items;
        internal Dictionary<string,byte[]> Hashes;
        internal bool Collect;
        readonly SHA256 sha=SHA256.Create();
        readonly byte[] buffer=new byte[131072];
        Entry current;
        long bytes;
        public void GetStream(uint id,out IWrite stream,int mode) {
            Token.ThrowIfCancellationRequested();
            if(mode!=0 || current!=null)throw Error=new InvalidDataException("검사할 항목을 읽지 못했습니다.");
            current=Items[(int)id];Item(current.Relative);
            bytes=0;
            stream=current.Folder?null:this;
        }
        public void PrepareOperation(int mode){Token.ThrowIfCancellationRequested();}
        public void Write(IntPtr data,uint size,IntPtr written) {
            if(size>current.Size-bytes)throw Error=new InvalidDataException("파일 크기가 다릅니다.");
            for(int pos=0;pos<size;) {
                Token.ThrowIfCancellationRequested();
                int n=(int)Math.Min(buffer.Length,size-pos);
                Marshal.Copy(IntPtr.Add(data,pos),buffer,0,n);
                sha.TransformBlock(buffer,0,n,null,0);
                pos+=n;
            }
            bytes+=size;
            if(written!=IntPtr.Zero)Marshal.WriteInt32(written,(int)size);
        }
        public void SetOperationResult(int result) {
            if(result!=0)throw Error=new InvalidDataException("압축 파일이 손상되었습니다.\n"+current.Relative);
            if(!current.Folder) {
                sha.TransformFinalBlock(buffer,0,0);
                byte[] hash;
                if(bytes!=current.Size || (!Collect && (!Hashes.TryGetValue(current.Relative,out hash) || !hash.SequenceEqual(sha.Hash))))
                    throw Error=new InvalidDataException("원본과 파일 내용이 다릅니다.\n"+current.Relative);
                if(Collect)Hashes.Add(current.Relative,sha.Hash);
                else Hashes.Remove(current.Relative);
                sha.Initialize();
            }
            Completed++;
            if(Meter!=null)Meter.Record(0,0,current.Relative,Completed);
            current=null;
        }
        public void Dispose(){sha.Dispose();}
    }
}
