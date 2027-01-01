using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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
                createdLow==other.createdLow && createdHigh==other.createdHigh &&
                (other.attributes&((uint)FileAttributes.ReparsePoint|(uint)FileAttributes.Directory))==0 && other.links==1;
        }
    }

    public partial class Archive {
        FileIdentity sourceIdentity;
        internal bool CanLaunch(Entry item) {
            return item!=null && !item.Folder && !item.ImplicitFolder && embedded==null && !Volumes.First(FileName) &&
                item.Relative!=null && item.Relative.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
        }
        internal void CheckLaunch(Entry item) {
            if(!CanLaunch(item) || item.Id>=Items.Count || Items[(int)item.Id]!=item ||
               item.Size<=0 || item.Relative.Length>1024 || FileName.StartsWith(@"\\",StringComparison.Ordinal) ||
               Regex.IsMatch(item.Relative+FileName,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\uFFFD]"))
                throw new InvalidDataException("파일 이름, 경로 또는 크기를 확인할 수 없어 실행할 수 없습니다.");
            Validate(item.Relative);
            if(item.Name.Length==4 || item.Name.TrimStart()!=item.Name)
                throw new InvalidDataException("실행 파일 이름을 확인해 주세요.");
        }
        // Read and copy the entire attachment record. Access errors must never be
        // interpreted as a missing stream. There is no fallback to an unmarked EXE.
        static byte[] Attachment(string file) {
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
        static void CopyAttachment(byte[] bytes,string file) {
            if(bytes==null)return;
            using(var h=CreateFile(file+":Zone.Identifier",0x40000000,0,IntPtr.Zero,1,0,IntPtr.Zero)) {
                if(h.IsInvalid)throw new IOException("임시 폴더에 다운로드 출처 표시를 보존할 수 없습니다.");
                using(var stream=new FileStream(h,FileAccess.Write))stream.Write(bytes,0,bytes.Length);
            }
        }
        void WriteExecutable(Entry item,FileStream output,Job job) {
            job.Route=Storage.Route(new[]{FileName},output.Name);
            if(UsesRust) {
                RustZip.Extract(FileName,null,new List<Entry>{item},job,Names==null?0:Names.Effective,Codec,output);
                if(output.Position!=item.Size)throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                return;
            }
            WithReader(job,r=>{
                uint count;r.Count(out count);
                uint i=item.Id;
                if(count!=Items.Count || i>=count)throw new InvalidDataException("원본 항목 수가 바뀌었습니다.");
                Entry current=ReadEntry(r,i);
                long kind=((long?)Field(r,i,53)??0)&0xf000;
                if(current.Relative!=item.Relative || current.Size!=item.Size || current.Crc!=item.Crc ||
                    current.Folder || current.Encrypted!=item.Encrypted || (kind!=0 && kind!=0x8000) ||
                    (bool?)Field(r,i,16)==true || (bool?)Field(r,i,17)==true || (bool?)Field(r,i,21)==true ||
                    Field(r,i,95)!=null || (bool?)ArchiveField(r,35)==true || ((long?)ArchiveField(r,39)??1)>1)
                    throw new InvalidDataException("일반 파일인지 확인할 수 없습니다. 압축 파일을 다시 확인해 주세요.");
                if(job.Meter!=null)job.Meter.Begin(job.Route,0,1,Engine,job.Settings.Mode);
                var ids=new[]{i};
                using(var op=new Unpacking{Preview=output,Meter=job.Meter,Items=Items,Wanted=new HashSet<uint>(ids),
                    Token=job.Token,Secret=job.Secret,Report=job.Report}) {
                    op.Check(r.Extract(ids,1,0,op),"실행 파일을 풀 수 없습니다.");
                    job.Asked|=op.Asked;
                    if(op.Done!=1 || op.PreviewSize!=item.Size)throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                }
                if(job.Meter!=null)job.Meter.Finish();
            });
        }
        internal TemporaryProgram PrepareProgram(Entry item,Job job) {
            job.Token.ThrowIfCancellationRequested();
            CheckLaunch(item);
            CheckParents(Path.GetDirectoryName(FileName));NoLink(FileName);
            using(var guard=File.OpenRead(FileName)) {
                if(!sourceIdentity.Same(guard.SafeFileHandle) || guard.Length!=Length || stamp!=File.GetLastWriteTimeUtc(FileName))
                    throw new IOException("원본 압축 파일이 바뀌었거나 확인할 수 없습니다. 다시 열어 주세요.");
                RepackTree(job.Token);
                byte[] attachment=Attachment(FileName);
                string temp=Path.GetFullPath(Path.GetTempPath());
                CheckParents(temp);
                if(temp.StartsWith(@"\\",StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(temp)).AvailableFreeSpace<item.Size)
                    throw new IOException("로컬 임시 폴더와 남은 디스크 공간을 확인해 주세요.");
                string directory=SafePath(temp,"MoaZip-"+Guid.NewGuid().ToString("N"));
                var program=new TemporaryProgram(directory,SafePath(directory,item.Name));
                if(!CreateDirectory(directory,IntPtr.Zero))throw new IOException("임시 폴더를 만들 수 없습니다.");
                try {
                    using(var output=program.Create()) {
                        CopyAttachment(attachment,program.FileName);
                        WriteExecutable(item,output,job);
                    }
                    job.Token.ThrowIfCancellationRequested();
                    program.Verify(item.Size);
                    byte[] mark=Attachment(program.FileName);
                    if(attachment==null?mark!=null:mark==null || !mark.SequenceEqual(attachment))
                        throw new IOException("다운로드 출처 표시가 일치하지 않습니다.");
                    job.Token.ThrowIfCancellationRequested();
                    return program;
                } catch {program.Dispose();throw;}
            }
        }
    }

    internal sealed class TemporaryProgram : IDisposable {
        internal readonly string DirectoryName,FileName;
        FileIdentity identity;
        SafeFileHandle directory;
        FileStream guard;
        const uint Delete=0x10000,ReadAttributes=0x80;
        const int OpenPoint=0x200000,BackupSemantics=0x2000000;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name,uint access,int share,IntPtr attrs,int mode,int flags,IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref int disposition,int size);
        internal TemporaryProgram(string folder,string path) {DirectoryName=folder;FileName=path;}
        internal FileStream Create() {
            directory=CreateFile(DirectoryName,ReadAttributes|Delete,3,IntPtr.Zero,3,BackupSemantics|OpenPoint,IntPtr.Zero);
            if(directory.IsInvalid)throw new IOException("임시 폴더를 보호할 수 없습니다.");
            Archive.CheckParents(DirectoryName);
            var output=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072);
            identity=FileIdentity.Read(output.SafeFileHandle);
            return output;
        }
        internal void Verify(long size) {
            Archive.CheckParents(DirectoryName);
            Archive.NoLink(FileName);
            guard=File.OpenRead(FileName);
            if(!identity.Same(guard.SafeFileHandle) || guard.Length!=size ||
                Directory.EnumerateFileSystemEntries(DirectoryName).Count()!=1)
                throw new IOException("임시 실행 파일 또는 폴더 내용이 바뀌었습니다.");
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
        public void Dispose() {
            if(directory==null || directory.IsInvalid || directory.IsClosed)return;
            if(guard!=null)guard.Dispose();
            int remove=1;
            // Never follow a link, remove a replacement, or recurse into files
            // created by the running program. A locked file is left untouched.
            using(var h=CreateFile(FileName,ReadAttributes|Delete,1,IntPtr.Zero,3,OpenPoint,IntPtr.Zero)) {
                if(!h.IsInvalid && identity.Same(h))SetFileInformationByHandle(h,4,ref remove,4);
            }
            SetFileInformationByHandle(directory,4,ref remove,4);
            directory.Dispose();
        }
    }
}
