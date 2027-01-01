using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Moa {
    // Remember the selected file, including replacements made before Save.
    internal sealed class CoverSource {
        internal readonly string PathName,Extension,Kind;
        readonly FileIdentity identity;
        internal CoverSource(string path) {
            PathName=Path.GetFullPath(path);
            Archive.Validate(Path.GetFileName(PathName));
            Extension=Path.GetExtension(PathName).ToLowerInvariant();
            Kind=ImageKind(Extension);
            if(Kind==null)throw new IOException("JPG, JPEG, PNG 또는 WebP 이미지를 선택해 주세요.");
            Archive.CheckParents(Path.GetDirectoryName(PathName));
            Archive.NoLink(PathName);
            using(var file=File.OpenRead(PathName))identity=FileIdentity.Read(file.SafeFileHandle);
        }
        internal static string ImageKind(string extension) {
            switch(extension) {
                case ".jpeg":case ".jpg":return "JPG";
                case ".png":return "PNG";
                case ".webp":return "WebP";
                default:return null;
            }
        }
        internal void Check(FileStream file) {
            if(!identity.Same(file.SafeFileHandle))throw new IOException("이미지가 변경되었거나 연결된 파일입니다. 다른 파일을 선택해 주세요.");
        }
    }

    public partial class Archive {
        static bool ZipStart(Stream file,long offset) {
            return Signature(file,offset,80,75,3,4) || Signature(file,offset,80,75,5,6);
        }
        static int PayloadFormat(Stream file,long offset) {
            if(ZipStart(file,offset))return 1;
            return Signature(file,offset,55,122,188,175,39,28)?7:0;
        }
        internal string CoverExtension {get{return format==7?".7z":".zip";}}
        internal string CoverImage {get{return imageKind;}}
        internal bool CanAttachCover {
            get {
                if(embedded!=null || (!UsesRust && format!=1 && format!=7) || Codec!=0 || Volumes.First(FileName))return false;
                string ext=Path.GetExtension(FileName).ToLowerInvariant();
                return ext==CoverExtension || (imageKind!=null && CoverSource.ImageKind(ext)==imageKind);
            }
        }
        // Only route an image to Open when an archive follows the actual image container.
        internal static bool ImageArchive(string path) {
            string expected=CoverSource.ImageKind(Path.GetExtension(path).ToLowerInvariant());
            if(expected==null)return false;
            try {
                using(var file=File.OpenRead(path)) {
                    string kind;
                    long end=ImageEnd(file,CancellationToken.None,out kind);
                    return end>0 && expected==kind && PayloadFormat(file,end)!=0;
                }
            } catch(IOException){} catch(UnauthorizedAccessException){}
            return false;
        }
        // Locate the end of the image by following its container. Never scan
        // comments, pixels or metadata for ZIP signatures.
        static long ImageEnd(Stream f,CancellationToken token,out string kind) {
            kind=null;
            if(Signature(f,0,255,216,255)) {
                kind="JPG";
                return JpegEnd(f,token);
            }
            if(Signature(f,0,137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82)) {
                kind="PNG";
                long pos=8;
                bool pixels=false;
                while(pos<=f.Length-12) {
                    token.ThrowIfCancellationRequested();
                    f.Position=pos;
                    long size=0;
                    for(int i=0;i<4;i++)size=size*256+f.ReadByte();
                    if(Signature(f,pos+4,73,69,78,68))
                        return pixels && size==0 && Signature(f,pos+8,174,66,96,130)?pos+12:0;
                    if(Signature(f,pos+4,73,68,65,84) && size>0)pixels=true;
                    pos+=size+12;
                }
            } else if(Signature(f,0,82,73,70,70) && Signature(f,8,87,69,66,80)) {
                kind="WebP";
                var reader=new BinaryReader(f);
                f.Position=4;
                long end=8L+reader.ReadUInt32();
                if(end>f.Length || (end&1)!=0)return 0;
                long pos=12;
                bool pixels=false;
                while(pos<=end-8) {
                    token.ThrowIfCancellationRequested();
                    f.Position=pos;
                    uint type=reader.ReadUInt32();
                    long size=reader.ReadUInt32();
                    // VP8, VP8L, ANMF. Chunks are padded to an even byte boundary.
                    if((type==0x20385056 && size>=10) || (type==0x4c385056 && size>=5) ||
                        (type==0x464d4e41 && size>=32))pixels=true;
                    pos+=8+size+(size&1);
                }
                return pixels && pos==end?end:0;
            }
            return 0;
        }
        static long JpegEnd(Stream f,CancellationToken token) {
            f.Position=2;
            bool scan=false;
            byte[] buffer=null;
            while(f.Position<f.Length) {
                token.ThrowIfCancellationRequested();
                if(scan) {
                    // Entropy-coded data escapes FF as FF 00. Restart markers
                    // and progressive scans may occur before the actual EOI.
                    if(buffer==null)buffer=new byte[65536];
                    int n=f.Read(buffer,0,buffer.Length);
                    if(n==0)return 0;
                    int i=Array.IndexOf(buffer,(byte)255,0,n);
                    while(i>=0 && i+1<n && buffer[i+1]==0)i=Array.IndexOf(buffer,(byte)255,i+2,n-i-2);
                    if(i<0)continue;
                    f.Position-=n-i;
                }
                if(f.ReadByte()!=255)return 0;
                int marker;
                do {
                    token.ThrowIfCancellationRequested();
                    marker=f.ReadByte();
                }while(marker==255);
                if(marker<0 || marker==216)return 0;
                if(marker==217)return buffer!=null?f.Position:0;
                if(scan && (marker==0 || (marker>=208 && marker<=215)))continue;
                if(marker==0 || f.Position>f.Length-2)return 0;
                int size=256*f.ReadByte()+f.ReadByte();
                if(size<2 || size-2>f.Length-f.Position)return 0;
                f.Position+=size-2;
                scan=marker==218;
            }
            return 0;
        }
        internal static void CreateWithImage(IEnumerable<string> paths,string dest,int level,Job job,string image,Action<int> phase=null) {
            CreateCovered(paths,dest,level,job,new CoverSource(image),phase);
        }
        static string CoverTarget(string dest,CoverSource image,string extension) {
            dest=Path.GetFullPath(dest);
            Validate(Path.GetFileName(dest));
            var suffix=Path.GetExtension(dest).ToLowerInvariant();
            if(suffix!=extension && suffix!=image.Extension)throw new IOException("확장자는 "+extension+" 또는 "+image.Extension+"로 지정해 주세요.");
            string parent=Path.GetDirectoryName(dest);
            if(!Directory.Exists(parent))throw new DirectoryNotFoundException("저장할 폴더를 확인해 주세요.");
            CheckParents(parent);
            if(File.Exists(dest) || Directory.Exists(dest))throw new IOException("기존 파일을 덮어쓸 수 없습니다. 새 이름을 선택해 주세요.");
            CheckParents(Path.GetDirectoryName(image.PathName));
            NoLink(image.PathName);
            return dest;
        }
        static long CheckCover(CoverSource image,FileStream source,Job job) {
            image.Check(source);
            string kind;
            if(source.Length>256L*1024*1024)throw new IOException("256 MB 이하의 이미지를 선택해 주세요.");
            long prefix=ImageEnd(source,job.Token,out kind);
            if(prefix==0 || kind!=image.Kind)throw new InvalidDataException("이미지가 손상되었거나 확장자와 실제 형식이 다릅니다.");
            if(prefix!=source.Length)throw new InvalidDataException("이미지 뒤에 압축 파일이나 다른 데이터가 있습니다. 원본 이미지를 선택해 주세요.");
            RustZip.CheckImage(image.PathName,job);
            return prefix;
        }
        // The native handler must agree with the exact image boundary and physical payload length.
        // This verifies metadata only. No entry is decrypted or recompressed.
        RepackLayout CoverLayout(Archive reader,FileStream file,Job job) {
            RepackLayout layout=null;
            reader.WithReader(job,r=>{
                layout=reader.ReadRepackLayout(r,file,true);
                CheckRepackSource(r,job,true);
            });
            return layout;
        }
        internal void AttachCover(string dest,CoverSource image,Job job,Action<int> phase=null) {
            job.Token.ThrowIfCancellationRequested();
            if(!CanAttachCover)throw new IOException("분할되지 않은 ZIP 또는 7Z 파일을 선택해 주세요.");
            dest=CoverTarget(dest,image,CoverExtension);
            string parent=Path.GetDirectoryName(dest);
            string output=Path.Combine(parent,".moa-"+Guid.NewGuid().ToString("N")+CoverExtension);
            CheckParents(Path.GetDirectoryName(FileName));NoLink(FileName);
            bool created=false;
            Action<int> step=n=>{
                if(phase!=null)phase(n);
                job.Token.ThrowIfCancellationRequested();
            };
            using(var guard=File.OpenRead(FileName))
            using(var picture=File.OpenRead(image.PathName))try {
                if(!sourceIdentity.Same(guard.SafeFileHandle))throw new IOException("압축 파일이 변경되었습니다. 다시 열어 주세요.");
                long prefix=CheckCover(image,picture,job);
                var layout=CoverLayout(RepackReader(),guard,job);
                if(layout.Image!=imageKind || layout.Prefix!=imageStart)throw new InvalidDataException(SpecialLimit);
                if(layout.Image!=null)StageImage(guard,layout,output,job,true);
                long size=guard.Length-layout.Prefix;
                string zone=ReadZone(FileName);
                if(zone!="4")zone=ReadZone(image.PathName)??zone;
                step(1);
                if(job.Meter!=null) {
                    job.Meter.Describe("이미지 붙이기",true);
                    job.Meter.Begin(Storage.Route(new[]{FileName,image.PathName},output),0,2,"복사 및 확인",job.Settings.Mode);
                }
                using(var combined=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    CopyBytes(picture,combined,prefix,job.Token);
                    CopyBytes(guard,combined,size,job.Token,layout.Prefix,n=>job.Record(n,2*size,"압축 파일 복사 중",0));
                    combined.Flush(true);
                }
                step(2);
                NoLink(output);
                if(zone!=null)Mark(output,zone);
                using(var locked=File.OpenRead(output)) {
                    if(locked.Length!=prefix+size)throw new InvalidDataException("결과 파일의 크기가 다릅니다.");
                    VerifyImage(picture,locked,prefix,job.Token);
                    guard.Position=layout.Prefix;
                    VerifyBytes(guard,locked,size,job.Token,"압축 데이터가 원본과 다릅니다.",
                        n=>job.Record(size+n,2*size,"원본과 비교 중",1));
                    var after=CoverLayout(new Archive(output){Names=Names},locked,job);
                    if(after.Image!=image.Kind || after.Prefix!=prefix)throw new InvalidDataException(SpecialLimit);
                    step(3);
                    image.Check(picture);
                    if(!sourceIdentity.Same(guard.SafeFileHandle))throw new IOException("압축 파일이 변경되었습니다.");
                    CheckParents(parent);
                }
                job.Token.ThrowIfCancellationRequested();
                File.Move(output,dest);
                created=false;
            } finally {if(created)File.Delete(output);}
        }
        internal static void CreateCovered(IEnumerable<string> paths,string dest,int level,Job job,CoverSource image,Action<int> phase,bool seven=false) {
            job.Token.ThrowIfCancellationRequested();
            string extension=seven?".7z":".zip";
            dest=CoverTarget(dest,image,extension);
            if(level!=0 && level!=1 && level!=5 && level!=9)throw new IOException("압축 수준을 확인해 주세요.");
            string parent=Path.GetDirectoryName(dest);
            string id=Path.Combine(parent,".moa-"+Guid.NewGuid().ToString("N"));
            string zip=id+"-data"+extension,output=id+extension;
            bool packed=false,created=false;
            Action<int> step=n=>{
                job.Token.ThrowIfCancellationRequested();
                if(phase!=null)phase(n);
                job.Token.ThrowIfCancellationRequested();
            };
            using(var source=File.OpenRead(image.PathName))try {
                long prefix=CheckCover(image,source,job);
                string zone=ReadZone(image.PathName);
                Dictionary<string,Entry> tree=null;
                Dictionary<string,byte[]> hashes=null;
                CreateCore(paths,zip,level,job,0,items=>{
                    tree=items.ToDictionary(x=>x.Relative,StringComparer.OrdinalIgnoreCase);
                    foreach(var item in items) {
                        job.Token.ThrowIfCancellationRequested();
                        if(zone=="4")break;
                        zone=ReadZone(item.Source)??zone;
                    }
                    hashes=HashFiles(null,tree,job);
                    step(1);
                });
                packed=true;
                step(2);
                NoLink(zip);
                using(var data=File.OpenRead(zip))
                using(var combined=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    CopyBytes(source,combined,prefix,job.Token);
                    CopyBytes(data,combined,data.Length,job.Token);
                }
                File.Delete(zip);packed=false;
                step(3);
                NoLink(output);
                if(zone!=null)Mark(output,zone);
                using(var locked=File.OpenRead(output)) {
                    VerifyImage(source,locked,prefix,job.Token);
                    var result=Open(output,job);
                    result.VerifyRepack(tree,hashes,job,locked,prefix);
                    step(4);
                    image.Check(source);
                    CheckParents(parent);
                    foreach(var item in tree.Values) {
                        job.Token.ThrowIfCancellationRequested();
                        NoLink(item.Source);
                        if(!item.Folder && (File.GetLastWriteTime(item.Source)!=item.Modified || new FileInfo(item.Source).Length!=item.Size))
                            throw new IOException("작업 중 파일이 바뀌었습니다.\n"+item.Source);
                    }
                }
                job.Token.ThrowIfCancellationRequested();
                File.Move(output,dest);
                created=false;
            } finally {
                try {if(created)File.Delete(output);}
                finally {if(packed)File.Delete(zip);}
            }
        }
    }
}
