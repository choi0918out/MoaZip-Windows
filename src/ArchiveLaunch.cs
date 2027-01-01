using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Moa {
    // BY_HANDLE_FILE_INFORMATION. A missing identity disables execution only.
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileIdentity {
        uint attributes,createdLow,createdHigh,accessLow,accessHigh,writeLow,writeHigh;
        uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileIdentity info);
        internal static FileIdentity Read(SafeFileHandle file) {
            FileIdentity info;
            return GetFileInformationByHandle(file,out info)?info:new FileIdentity();
        }
        internal bool Same(SafeFileHandle file) {
            var other=Read(file);
            return (indexHigh|indexLow)!=0 && volume==other.volume && indexHigh==other.indexHigh && indexLow==other.indexLow &&
                createdLow==other.createdLow && createdHigh==other.createdHigh && attributes==other.attributes &&
                sizeHigh==other.sizeHigh && sizeLow==other.sizeLow && writeLow==other.writeLow && writeHigh==other.writeHigh &&
                (other.attributes&((uint)FileAttributes.ReparsePoint|(uint)FileAttributes.Directory))==0 && other.links==1;
        }
    }

    public partial class Archive {
        FileIdentity sourceIdentity;
        internal bool CanLaunch(Entry item) {
            return item!=null && !item.Folder && !item.ImplicitFolder && embedded==null && !Volumes.First(FileName) &&
                item.Relative!=null && item.Relative.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
        }
        static readonly Regex HiddenName=new Regex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\uFFFD]");
        internal static long LaunchSpace() {
            string temp=Path.GetFullPath(Path.GetTempPath());
            if(temp.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("로컬 임시 폴더를 확인해 주세요.");
            return new DriveInfo(Path.GetPathRoot(temp)).AvailableFreeSpace;
        }
        internal long CheckLaunch(Entry item) {
            if(!CanLaunch(item) || item.Id>=Items.Count || Items[(int)item.Id]!=item ||
               item.Size<=0 || item.Relative.Length>1024 || FileName.StartsWith(@"\\",StringComparison.Ordinal) ||
               HiddenName.IsMatch(item.Relative+FileName))
                throw new InvalidDataException("파일 이름, 경로 또는 크기를 확인할 수 없어 실행할 수 없습니다.");
            Validate(item.Relative);
            if(item.Name.Length==4 || item.Name.TrimStart()!=item.Name)
                throw new InvalidDataException("실행 파일 이름을 확인해 주세요.");
            long total=0;
            foreach(var entry in Items) {
                if(entry.Folder?entry.Size>0:entry.Size<0 || entry.Size>long.MaxValue-total)
                    throw new InvalidDataException("전체 압축 해제 크기를 확인할 수 없습니다.");
                if(!entry.Folder)total+=entry.Size;
            }
            return total;
        }
        // Read and copy the entire attachment record. Access errors must never be
        // interpreted as a missing stream. There is no fallback to an unmarked EXE.
        internal static byte[] Attachment(string file) {
            using(var handle=CreateFile(file+":Zone.Identifier",0x80000000,1,IntPtr.Zero,3,0,IntPtr.Zero)) {
                if(handle.IsInvalid) {
                    if(Marshal.GetLastWin32Error()==2)return null;
                    throw new IOException("다운로드 출처 표시를 확인할 수 없습니다.");
                }
                using(var stream=new FileStream(handle,FileAccess.Read))
                using(var reader=new BinaryReader(stream)) {
                    long length=stream.Length;
                    if(length<=0 || length>65536)throw new IOException("다운로드 출처 표시의 크기를 확인해 주세요.");
                    byte[] bytes=reader.ReadBytes((int)length);
                    if(bytes.Length!=length)throw new EndOfStreamException();
                    return bytes;
                }
            }
        }
        internal static void CopyAttachment(byte[] bytes,string file) {
            if(bytes==null)return;
            using(var h=CreateFile(file+":Zone.Identifier",0x40000000,0,IntPtr.Zero,1,0,IntPtr.Zero)) {
                if(h.IsInvalid)throw new IOException("임시 폴더에 다운로드 출처 표시를 보존할 수 없습니다.");
                using(var stream=new FileStream(h,FileAccess.Write))stream.Write(bytes,0,bytes.Length);
            }
        }
        void CheckLaunchEntries(IReader reader,Job job) {
            if((bool?)ArchiveField(reader,35)==true || ((long?)ArchiveField(reader,39)??1)>1)
                throw new InvalidDataException("분할 압축 파일은 먼저 직접 풀어 주세요.");
            foreach(var item in Items) {
                job.Token.ThrowIfCancellationRequested();
                uint i=item.Id;
                Entry current=ReadEntry(reader,i);
                long kind=((long?)Field(reader,i,53)??0)&0xf000;
                if(current.Relative!=item.Relative || current.Size!=item.Size || current.Crc!=item.Crc ||
                    current.Folder!=item.Folder || current.Encrypted!=item.Encrypted ||
                    (kind!=0 && kind!=(item.Folder?0x4000:0x8000)) || (bool?)Field(reader,i,16)==true ||
                    (bool?)Field(reader,i,17)==true || (bool?)Field(reader,i,21)==true || Field(reader,i,95)!=null)
                    throw new InvalidDataException("변경되었거나 일반 파일 또는 폴더가 아닌 항목이 있습니다.\n"+item.Relative);
            }
        }
        internal TemporaryProgram PrepareProgram(Entry item,Job job) {
            job.Token.ThrowIfCancellationRequested();
            long total=CheckLaunch(item);
            if(total>LaunchSpace())throw new IOException("전체 압축을 풀 임시 디스크 공간이 부족합니다.");
            CheckParents(Path.GetDirectoryName(FileName));NoLink(FileName);
            using(var guard=File.OpenRead(FileName)) {
                if(!sourceIdentity.Same(guard.SafeFileHandle) || guard.Length!=Length || stamp!=File.GetLastWriteTimeUtc(FileName))
                    throw new IOException("원본 압축 파일이 바뀌었거나 확인할 수 없습니다. 다시 열어 주세요.");
                var tree=RepackTree(job.Token);
                string root=SafePath(Path.GetTempPath(),"MoaZip-"+Guid.NewGuid().ToString("N"));
                for(int i=0;i<Items.Count;i++) {
                    job.Token.ThrowIfCancellationRequested();
                    if(Items[i].Id!=i || HiddenName.IsMatch(Items[i].Relative))
                        throw new InvalidDataException("압축 파일의 경로나 목록을 확인할 수 없습니다.");
                    SafePath(root,Items[i].Relative);
                }
                byte[] mark=Attachment(FileName);
                var program=new TemporaryProgram(root,SafePath(root,item.Relative));
                Extract(root,null,job,ExtractMode.Folder,launch:true);
                try {
                    program.Verify(tree,mark,job,total);
                    job.Token.ThrowIfCancellationRequested();
                    return program;
                } catch {
                    program.Dispose();
                    // The directory is still private. No process has been started.
                    if(Directory.Exists(root))Directory.Delete(root,true);
                    throw;
                }
            }
        }
    }

    internal sealed class TemporaryProgram : IDisposable {
        internal readonly string DirectoryName,FileName;
        sealed class Original {
            internal string Path;
            internal FileIdentity Identity;
            internal byte[] Hash;
        }
        readonly List<Original> files=new List<Original>();
        readonly List<FileStream> guards=new List<FileStream>();
        readonly List<SafeFileHandle> directories=new List<SafeFileHandle>();
        const uint Delete=0x10000,ReadAttributes=0x80,GenericRead=0x80000000;
        const int OpenPoint=0x200000,BackupSemantics=0x2000000;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name,uint access,int share,IntPtr attrs,int mode,int flags,IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref int disposition,int size);
        internal TemporaryProgram(string folder,string path) {DirectoryName=folder;FileName=path;}
        // Keep every original directory pinned without delete sharing until cleanup.
        // Never enumerate the tree again after the process is allowed to start.
        internal void Verify(Dictionary<string,Entry> tree,byte[] mark,Job job,long total) {
            if(job.Meter!=null) {
                job.Meter.Describe("실행 파일 및 출처 확인",false,total);
                job.Meter.Begin(job.Route,1,tree.Count,"SHA-256",job.Settings.Mode);
            }
            var folders=tree.Values.Where(e=>e.Folder).Select(e=>Archive.SafePath(DirectoryName,e.Relative));
            int found=0;
            foreach(string dir in new[]{DirectoryName}.Concat(folders.OrderBy(path=>path.Length))) {
                job.Token.ThrowIfCancellationRequested();
                Archive.CheckParents(dir);
                var handle=CreateFile(dir,ReadAttributes|Delete,3,IntPtr.Zero,3,BackupSemantics|OpenPoint,IntPtr.Zero);
                directories.Add(handle);
                if(handle.IsInvalid)throw new IOException("임시 폴더를 보호할 수 없습니다.");
                Archive.NoLink(dir);
                foreach(string child in Directory.EnumerateFileSystemEntries(dir)) {
                    job.Token.ThrowIfCancellationRequested();
                    string name=child.Substring(DirectoryName.Length+1);
                    Entry entry;
                    if(!tree.TryGetValue(name,out entry) || entry.Relative!=name || entry.Folder!=Directory.Exists(child))
                        throw new IOException("임시 폴더 내용이 바뀌었습니다.");
                    found++;
                }
            }
            if(found!=tree.Count)throw new IOException("임시 폴더의 항목 수가 다릅니다.");
            byte[] buffer=new byte[131072];
            long done=0;
            using(var sha=SHA256.Create())foreach(var entry in tree.Values) {
                job.Token.ThrowIfCancellationRequested();
                if(entry.Folder)continue;
                string path=Archive.SafePath(DirectoryName,entry.Relative);
                Archive.NoLink(path);
                var stream=File.OpenRead(path);
                guards.Add(stream);
                Archive.CopyAttachment(mark,path);
                byte[] copy=Archive.Attachment(path);
                if(mark==null?copy!=null:copy==null || !copy.SequenceEqual(mark))
                    throw new IOException("다운로드 출처 표시가 일치하지 않습니다.");
                var identity=FileIdentity.Read(stream.SafeFileHandle);
                if(!identity.Same(stream.SafeFileHandle) || stream.Length!=entry.Size)
                    throw new IOException("임시 파일이 바뀌었습니다.");
                if(path==FileName) {
                    VerifyExecutable(stream,entry.Size);
                    stream.Position=0;
                }
                sha.Initialize();
                int n;
                while((n=stream.Read(buffer,0,buffer.Length))!=0) {
                    job.Token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer,0,n,null,0);
                    done+=n;
                    job.Record(done,total,entry.Relative,files.Count);
                }
                sha.TransformFinalBlock(buffer,0,0);
                files.Add(new Original{Path=path,Identity=identity,Hash=sha.Hash});
            }
            if(job.Meter!=null)job.Meter.Finish();
        }
        static void VerifyExecutable(FileStream guard,long size) {
            // Reject renamed documents and DLLs before asking the Windows shell.
            using(var r=new BinaryReader(guard,System.Text.Encoding.UTF8,true)) {
                if(size>=88 && r.ReadUInt16()==0x5a4d) {
                    guard.Position=0x3c;
                    long pe=r.ReadUInt32();
                    if(pe>=64 && pe<=size-24) {
                        guard.Position=pe;
                        if(r.ReadUInt32()==0x4550) {
                            guard.Position=pe+22;
                            if((r.ReadUInt16()&0x2002)==2)return;
                        }
                    }
                }
            }
            throw new InvalidDataException("Windows 실행 파일 형식이 아닙니다.");
        }
        internal void ReleaseFiles() {
            foreach(var guard in guards)guard.Dispose();
            guards.Clear();
        }
        public void Dispose() {
            ReleaseFiles();
            int remove=1;
            using(var sha=SHA256.Create())foreach(var file in files) {
                try {
                    Archive.CheckParents(Path.GetDirectoryName(file.Path));
                    using(var h=CreateFile(file.Path,GenericRead|Delete,1,IntPtr.Zero,3,OpenPoint,IntPtr.Zero)) {
                        if(h.IsInvalid || !file.Identity.Same(h))continue;
                        using(var stream=new FileStream(h,FileAccess.Read,131072))
                            if(sha.ComputeHash(stream).SequenceEqual(file.Hash))SetFileInformationByHandle(h,4,ref remove,4);
                    }
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            files.Clear();
            for(int i=directories.Count-1;i>=0;i--)using(var h=directories[i]) {
                if(!h.IsInvalid)SetFileInformationByHandle(h,4,ref remove,4);
            }
            directories.Clear();
        }
    }
}
