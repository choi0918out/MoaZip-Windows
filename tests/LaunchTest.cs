using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Moa;

class LaunchTest {
    static void Check(bool ok,string message) {if(!ok)throw new Exception(message);}
    static void Reject(Action test,string message) {
        try {test();}
        catch(IOException) {return;}
        catch(InvalidDataException) {return;}
        throw new Exception(message);
    }
    // Only a minimal PE header. The test never starts this file.
    internal static byte[] Header() {
        var bytes=new byte[100];
        bytes[0]=77;bytes[1]=90;bytes[60]=64;bytes[64]=80;bytes[65]=69;bytes[86]=2;
        return bytes;
    }
    static string Zip(string root,params string[] names) {
        string path=Path.Combine(root,Guid.NewGuid()+".zip");
        using(var zip=new ZipArchive(File.Create(path),ZipArchiveMode.Create)) {
            foreach(var name in names)using(var output=zip.CreateEntry(name).Open())output.Write(Header(),0,100);
        }
        return path;
    }
    static void Run(string root) {
        string dir=Directory.CreateDirectory(Path.Combine(root,"패키지")).FullName;
        string exe=Path.Combine(dir,"설치 파일.ExE");
        File.WriteAllBytes(exe,Header());
        File.WriteAllText(Path.Combine(dir,"도움.dll"),"필요한 파일");
        foreach(var ext in new[]{"zip","7z","tar","tar.zst","tar.lz4"}) {
            string file=Path.Combine(root,"프로그램."+ext);
            Archive.Create(new[]{dir},file,1,new Job());
            Archive.Mark(file,"3");
            var a=Archive.Open(file,new Job());
            var item=a.Items.Single(e=>e.Name.EndsWith(".ExE"));
            Check(!a.CanLaunch(a.Items.Single(e=>e.Name.EndsWith(".dll"))),"DLL");
            string folder;
            using(var p=a.PrepareProgram(item,new Job())) {
                folder=p.DirectoryName;
                Check(Path.GetFileName(p.FileName)==item.Name && Directory.GetFileSystemEntries(folder).Length==1,"단일 파일");
                Check(Archive.ReadZone(p.FileName)=="3" && Header().SequenceEqual(File.ReadAllBytes(p.FileName)),"출처 및 내용");
            }
            Check(!Directory.Exists(folder),"종료 후 정리 "+folder);
            using(var p=a.PrepareProgram(item,new Job())) {
                Check(folder!=p.DirectoryName,"고유 임시 폴더");
                folder=p.DirectoryName;
                File.WriteAllText(Path.Combine(folder,"추가.txt"),"보존");
            }
            Check(Directory.GetFileSystemEntries(folder).Length==1 && File.ReadAllText(Path.Combine(folder,"추가.txt"))=="보존","다른 파일 보존");
            File.Delete(Path.Combine(folder,"추가.txt"));Directory.Delete(folder);
            Console.WriteLine(ext+" 단일 파일, 출처, 내용, 정리, 추가 파일 보존 통과");
        }
        var path=Zip(root,"app.exe");
        var source=Archive.Open(path,new Job());
        var selected=source.Items.Single();
        Check(!source.CanLaunch(new Entry{Relative="a.exe",Folder=true}),"폴더");
        Reject(()=>source.PrepareProgram(new Entry{Relative="app.exe",Size=100},new Job()),"목록 밖 항목");
        var nested=source.OpenInside(new Entry{Relative="inner.zip"},File.ReadAllBytes(path),new Job());
        Check(!nested.CanLaunch(nested.Items.Single()),"내부 압축");
        foreach(var bad in new[]{"..\\app.exe","C:\\app.exe","foo:bar.exe","A\u202Etxt.exe","A\u2066x.exe","A\u007f.exe","NUL.exe","X\\..\\x.exe"}) {
            selected.Relative=bad;
            Reject(()=>source.PrepareProgram(selected,new Job()),"이상 경로 "+bad);
        }
        selected.Relative="app.exe";
        selected.Size=0;Reject(()=>source.PrepareProgram(selected,new Job()),"크기 미확인");
        selected.Size=99;Reject(()=>source.PrepareProgram(selected,new Job()),"크기 불일치");
        selected.Size=100;
        try {source.PrepareProgram(selected,new Job{Token=new CancellationToken(true)});throw new Exception("취소");}
        catch(OperationCanceledException){}
        string lockedPath,lockDir;
        using(var p=source.PrepareProgram(selected,new Job())) {
            lockedPath=p.FileName;lockDir=p.DirectoryName;
            using(var f=File.OpenRead(lockedPath))p.Dispose();
            Check(File.Exists(lockedPath),"잠금 해제 전 파일 삭제");
        }
        File.Delete(lockedPath);Directory.Delete(lockDir);
        DateTime stamp=File.GetLastWriteTimeUtc(path);
        File.Move(path,path+".bak");File.Copy(path+".bak",path);File.SetLastWriteTimeUtc(path,stamp);
        Reject(()=>source.PrepareProgram(selected,new Job()),"같은 시각과 크기의 원본 교체");
        foreach(var names in new[]{new[]{"a.exe","A.EXE"},new[]{"a.exe","a.exe/sub"}}) {
            var a=Archive.Open(Zip(root,names),new Job());
            Reject(()=>a.PrepareProgram(a.Items[0],new Job()),"경로 충돌");
        }
        var link=Zip(root,"바로가기.exe");
        using(var zip=new ZipArchive(File.Open(link,FileMode.Open,FileAccess.ReadWrite),ZipArchiveMode.Update))
            zip.Entries[0].ExternalAttributes=(int)FileAttributes.ReparsePoint;
        Reject(()=>{
            var linked=Archive.Open(link,new Job());
            using(linked.PrepareProgram(linked.Items[0],new Job())){}
        },"링크 항목");
        string swap=Directory.CreateDirectory(Path.Combine(root,"교체 보호")).FullName;
        string swapped=Path.Combine(swap,"app.exe");
        using(var p=new TemporaryProgram(swap,swapped)) {
            using(var output=p.Create())output.Write(Header(),0,100);
            File.Delete(swapped);
            File.WriteAllText(swapped,"보존할 파일");
            Reject(()=>p.Verify(100),"임시 파일 교체");
        }
        Check(File.ReadAllText(swapped)=="보존할 파일","바뀐 파일 삭제");
        File.WriteAllText(exe,"일반 문서");
        var renamed=Path.Combine(root,"문서.zip");
        Archive.Create(new[]{exe},renamed,1,new Job());
        var doc=Archive.Open(renamed,new Job());
        Reject(()=>doc.PrepareProgram(doc.Items[0],new Job()),"실행 파일 형식");
        Console.WriteLine("취소, 잠금, 변경, 링크, 임시 파일 교체, 위장 이름, 경로 충돌, 내부 압축, 잘못된 EXE 차단 통과");
        using(var f=File.Create(exe)) {f.Write(Header(),0,100);f.SetLength(64*1024*1024+1);}
        string large=Path.Combine(root,"큰 파일.zip");
        Archive.Create(new[]{exe},large,1,new Job());
        var big=Archive.Open(large,new Job());
        Reject(()=>big.PreviewBytes(big.Items.Single(),new Job()),"미리보기 한도");
        using(var p=big.PrepareProgram(big.Items.Single(),new Job()))Check(new FileInfo(p.FileName).Length==64*1024*1024+1,"큰 파일");
        Console.WriteLine("64 MiB 초과 스트리밍 및 기존 미리보기 한도 통과");
    }
    static int Main() {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","launch-"+Guid.NewGuid().ToString("N"))).FullName;
        try {Run(root);return 0;}
        catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally {Directory.Delete(root,true);}
    }
}
