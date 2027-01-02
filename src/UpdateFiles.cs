using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Moa {
    // Only replace a complete, unmodified layout. Never merge downloaded paths into an installation.
    internal static class UpdateFiles {
        internal const string Exe="MoaZip.exe";
        static readonly string[] Folders={"icons","licenses","Associations"};
        static readonly string[] Files=new[]{Exe,"moazip-core.exe","MoaZipMenu.dll","7z.dll","README.md",
            "licenses/7z2606-src.tar.xz","licenses/copying.txt","licenses/License.txt",
            "licenses/COPYRIGHT-library.html","licenses/Rust-dependencies.txt"}
            .Concat(Formats.Extensions.Select(e=>"icons/"+e+".ico"))
            .Concat(Formats.Extensions.Select(e=>"Associations/MoaZip-Default."+e)).ToArray();
        internal const string LayoutError="배포 파일이 누락되거나 변경되었습니다. 개인 파일을 옮기고 공식 ZIP의 전체 구성을 확인하세요.";
        internal const string Locked="다른 모아집 창과 파일을 사용하는 프로그램을 닫으세요. 탐색기가 DLL을 사용 중이면 탐색기를 다시 시작하세요.";
        internal static void Plain(string path) {
            for(string part=Path.GetFullPath(path);part!=null;part=Path.GetDirectoryName(part))
                if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("연결된 경로에서는 업데이트할 수 없습니다.");
        }
        internal static void Location(string root) {
            if(Path.GetDirectoryName(root)==null || root.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(root)).DriveType!=DriveType.Fixed)
                throw new InvalidDataException("로컬 드라이브의 별도 폴더에서 업데이트하세요.");
            if(Regex.IsMatch(root,@"\\dist\\[0-9]+\.[0-9]+(\.[0-9]+)?\\MoaZip\z",RegexOptions.IgnoreCase))
                throw new InvalidDataException("버전 보관본은 교체하지 않습니다. Current에서 실행하세요.");
            Plain(root);
        }
        static void Size(string name,long size) {
            if(size<0 || size>Release.ZipLimit || name.StartsWith("Associations/",StringComparison.Ordinal)!=(size==0))
                throw new InvalidDataException(LayoutError);
        }
        static void VersionCheck(string root,Version version) {
            string path=Path.Combine(root,Exe);
            var info=FileVersionInfo.GetVersionInfo(path);
            var assembly=System.Reflection.AssemblyName.GetAssemblyName(path);
            if(info.ProductName!="모아집" || info.FileVersion!=version.ToString() || assembly.Version!=version ||
                assembly.Name!="MoaZip" || assembly.ProcessorArchitecture!=System.Reflection.ProcessorArchitecture.Amd64)
                throw new InvalidDataException("실행 파일의 제품 또는 버전이 릴리스와 다릅니다.");
        }
        internal static void Check(string root,Version version,bool exclusive=false,Dictionary<string,string> hashes=null,Dictionary<string,string> actual=null) {
            Location(root);
            var expected=new HashSet<string>(Files.Concat(Folders),StringComparer.Ordinal);
            foreach(var folder in new[]{""}.Concat(Folders)) {
                string dir=Path.Combine(root,folder);
                Plain(dir);
                foreach(string path in Directory.GetFileSystemEntries(dir)) {
                    string name=path.Substring(root.Length+1).Replace('\\','/');
                    if(!expected.Remove(name) || Directory.Exists(path)!=Folders.Contains(name))
                        throw new InvalidDataException(LayoutError);
                    Plain(path);
                    if(Folders.Contains(name))continue;
                    Size(name,new FileInfo(path).Length);
                    if(exclusive || hashes!=null || actual!=null) {
                        using(var file=File.Open(path,FileMode.Open,exclusive?FileAccess.ReadWrite:FileAccess.Read,exclusive?FileShare.None:FileShare.Read)) {
                            if(actual!=null || hashes!=null) {
                                string digest=Release.Hash(file);
                                if(actual!=null)actual.Add(name,digest);
                                if(hashes!=null && digest!=hashes[name])throw new InvalidDataException(LayoutError);
                            }
                        }
                    }
                }
            }
            if(expected.Count!=0)throw new InvalidDataException(LayoutError);
            VersionCheck(root,version);
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectory(string path,IntPtr security);
        internal static string Fresh(string parent,string prefix) {
            Plain(parent);
            string path=Path.Combine(parent,".MoaZip-"+prefix+"-"+Guid.NewGuid().ToString("N"));
            if(!CreateDirectory(path,IntPtr.Zero))throw new IOException("폴더를 만들 수 없습니다. 쓰기 권한과 경로 길이를 확인하세요.");
            Plain(path);
            return path;
        }
        internal static Dictionary<string,string> Unpack(byte[] bytes,string stage,Release release) {
            release.Verify(bytes);
            Plain(stage);
            var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var zip=new ZipArchive(new MemoryStream(bytes),ZipArchiveMode.Read)) {
                if(zip.Entries.Count!=Files.Length)throw new InvalidDataException(LayoutError);
                foreach(string dir in Folders)
                    if(!CreateDirectory(Path.Combine(stage,dir),IntPtr.Zero))throw new IOException(LayoutError);
                long left=128*1024*1024;
                var buffer=new byte[65536];
                foreach(var entry in zip.Entries) {
                    // Never use archive text as a path. Accept only exact forward-slash names.
                    string name=Files.SingleOrDefault(f=>entry.FullName=="MoaZip/"+f);
                    int type=(entry.ExternalAttributes>>16)&0xF000;
                    if(name==null || hashes.ContainsKey(name) || (type!=0 && type!=0x8000) ||
                        (entry.ExternalAttributes&(int)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                        throw new InvalidDataException(LayoutError);
                    Size(name,entry.Length);
                    if((left-=entry.Length)<0)throw new InvalidDataException(LayoutError);
                    string path=Path.Combine(stage,name);
                    Plain(Path.GetDirectoryName(path));
                    using(var source=entry.Open())
                    using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
                        int count;
                        while((count=source.Read(buffer,0,buffer.Length))>0) {
                            if(file.Length+count>entry.Length)throw new InvalidDataException(LayoutError);
                            file.Write(buffer,0,count);
                        }
                        if(file.Length!=entry.Length)throw new InvalidDataException(LayoutError);
                        file.Position=0;
                        hashes.Add(name,Release.Hash(file));
                    }
                }
            }
            Check(stage,release.Number,false,hashes);
            return hashes;
        }
        internal static bool Clean(string root) {
            try {
                Plain(root);
                foreach(string name in Files) {
                    string path=Path.Combine(root,name);
                    if(File.Exists(path)){Plain(path);File.Delete(path);}
                }
                foreach(string name in Folders) {
                    string path=Path.Combine(root,name);
                    if(Directory.Exists(path)){Plain(path);Directory.Delete(path);}
                }
                Directory.Delete(root);
                return true;
            } catch(Exception){return false;}
        }
        // stage and backup are siblings on the same volume. Keep the backup until launch succeeds.
        internal static string Apply(string root,string stage,Version old,Version next,Dictionary<string,string> hashes,Func<bool> restart) {
            string backup=stage+"-previous";
            if(Path.GetDirectoryName(root)!=Path.GetDirectoryName(stage) || next<=old)throw new InvalidDataException(LayoutError);
            Check(stage,next,true,hashes);
            for(int attempt=0;;attempt++) {
                try {Check(root,old,true);break;}
                catch(IOException){if(attempt>=8)throw new IOException(Locked);Thread.Sleep(250);}
            }
            Directory.Move(root,backup);
            bool installed=false;
            try {
                Check(backup,old,true);
                Directory.Move(stage,root);
                installed=true;
                Check(root,next,true,hashes);
                if(!restart())return backup;
            } catch {
                try {
                    if(installed)Directory.Move(root,stage);
                    Directory.Move(backup,root);
                } catch {throw new IOException("기존 폴더를 직접 복원하세요.\n"+backup);}
                throw;
            }
            return Clean(backup)?null:backup;
        }
    }
}
