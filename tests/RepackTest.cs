using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using Moa;

class RepackTest {
    static void Check(bool value,string test) {if(!value)throw new Exception(test);}
    static void Reject(Action work,string expected=null) {
        try {work();}
        catch(Exception e) {
            if(!(e is IOException || e is InvalidDataException || e is OperationCanceledException) ||
               (expected!=null && !e.Message.Contains(expected)))throw;
            return;
        }
        throw new Exception("중단되어야 하는 작업입니다.");
    }
    static void Zip(string file,params string[] names) {
        using(var z=new ZipArchive(File.Create(file),ZipArchiveMode.Create,false,Encoding.UTF8))
            foreach(var name in names) {
                var e=z.CreateEntry(name,CompressionLevel.NoCompression);
                if(!name.EndsWith("/"))using(var s=e.Open())s.WriteByte(7);
            }
    }
    static void CheckClean(string root) {
        Check(!Directory.EnumerateFileSystemEntries(root,".moa-*").Any(),"임시 항목 정리");
    }
    static void Test(string root) {
        string zip=Path.Combine(root,"원본.zip"),dest=Path.Combine(root,"결과.7z");
        Zip(zip,"루트.txt","자료/한글/파일.dat","자료/빈 폴더/","비어 있음/");
        Archive.Mark(zip,"3");
        var before=File.ReadAllBytes(zip);
        var source=Archive.Open(zip,new Job());
        long created=source.Repack(dest,9,new Job{Meter=new Transfer()});
        Check(created==new FileInfo(dest).Length && Archive.ReadZone(dest)=="3","용량과 출처");
        var result=Archive.Open(dest,new Job());
        string next=Path.Combine(root,"최종.zip");
        result.Repack(next,5,new Job());
        var a=Archive.Open(next,new Job());
        string files=a.Extract(Path.Combine(root,"검사"),null,new Job());
        Check(a.Items.Count==6 && Directory.Exists(Path.Combine(files,@"자료\빈 폴더")) &&
            Directory.Exists(Path.Combine(files,"비어 있음")) && File.ReadAllBytes(Path.Combine(files,@"자료\한글\파일.dat")).Single()==7 &&
            File.Exists(Path.Combine(files,"루트.txt")) && Archive.ReadZone(next)=="3","폴더 구성 및 한글");
        string big=Path.Combine(root,"큰 파일.bin"),zero=Path.Combine(root,"0바이트");
        File.WriteAllBytes(big,new byte[2*1024*1024]);File.WriteAllBytes(zero,new byte[0]);
        string tar=Path.Combine(root,"입력.tar"),small=Path.Combine(root,"작은.zip");
        Archive.Create(new[]{big,zero},tar,0,new Job());
        Check(Archive.Open(tar,new Job()).Repack(small,9,new Job())<new FileInfo(tar).Length,"무압축 TAR에서 ZIP으로");
        Check(Archive.Open(small,new Job()).Items.Any(x=>x.Name=="0바이트" && x.Size==0),"빈 파일");
        string legacy=Path.Combine(root,"기존 코드페이지.zip");
        using(var z=new ZipArchive(File.Create(legacy),ZipArchiveMode.Create,false,Encoding.GetEncoding(949)))
            using(var s=z.CreateEntry("한글/이름.txt").Open())s.WriteByte(42);
        string korean=Path.Combine(root,"한글.7z");
        Archive.Open(legacy,new Job(),949).Repack(korean,1,new Job());
        Check(Archive.Open(korean,new Job()).Items.Any(x=>x.Relative==@"한글\이름.txt"),"한국어 코드페이지");
        string empty=Path.Combine(root,"빈 폴더만.zip");
        Zip(empty,"폴더/하위/");
        Archive.Open(empty,new Job()).Repack(Path.Combine(root,"빈 폴더만.7z"),1,new Job());
        string large=Path.Combine(root,"저장만.zip");
        Archive.Create(new[]{big,zero},large,0,new Job());
        var stored=Archive.Open(large,new Job());
        long compressed=stored.Repack(Path.Combine(root,"최대.7z"),9,new Job());
        Console.WriteLine("저장만 ZIP "+stored.Length+"바이트 → 최대 7Z "+compressed+"바이트");
        using(var cancel=new CancellationTokenSource()) {
            bool hashing=false;
            var job=new Job{Token=cancel.Token,Report=(percent,item)=>{if(hashing && percent>0 && percent<100)cancel.Cancel();}};
            string target=Path.Combine(root,"도중 취소.zip");
            Reject(()=>stored.Repack(target,5,job,n=>{hashing=n==2;}));
            Check(cancel.IsCancellationRequested && !File.Exists(target),"스트리밍 도중 취소");
            CheckClean(root);
        }
        var code=new[]{"src","README.md","BUILD.md"};
        string project=Path.Combine(root,"코드와 문서.zip");
        Archive.Create(code,project,0,new Job());
        var input=Archive.Open(project,new Job());
        long output=input.Repack(Path.Combine(root,"코드와 문서.7z"),9,new Job());
        Console.WriteLine("소스와 문서 저장만 ZIP "+input.Length+"바이트 → 최대 7Z "+output+"바이트");
        foreach(string name in new[]{"sample.rar","sample5.rar"}) {
            string sample=Path.Combine("build",name);
            if(!File.Exists(sample))continue;
            var rar=Archive.Open(sample,new Job());
            rar.Repack(Path.Combine(root,name+".zip"),1,new Job());
            Console.WriteLine(name+" 다시 압축 통과");
        }
        Console.WriteLine("ZIP → 7Z → ZIP, TAR, 한글, 빈 폴더·파일, 출처, 용량 통과");
        Reject(()=>source.Repack(zip,9,new Job()),"덮어쓸");
        Reject(()=>source.Repack(dest,9,new Job()),"덮어쓸");
        Reject(()=>source.Repack(tar,9,new Job()),"형식");
        string failure=Path.Combine(root,"실패.zip");
        foreach(int step in new[]{1,2,3,4})using(var cancel=new CancellationTokenSource()) {
            Reject(()=>source.Repack(failure,1,new Job{Token=cancel.Token},n=>{if(n==step)cancel.Cancel();}));
            Check(cancel.IsCancellationRequested && !File.Exists(failure),"단계 취소");
            CheckClean(root);
        }
        Reject(()=>source.Repack(failure,5,new Job(),n=>{if(n==4)File.WriteAllText(failure,"기존");}),"덮어쓸");
        Check(File.ReadAllText(failure)=="기존","작업 도중 생성된 파일 보존");File.Delete(failure);
        Reject(()=>source.Repack(failure,5,new Job(),n=>{
            if(n!=4)return;
            string temp=Directory.GetFiles(root,".moa-*.zip").Single();
            using(var z=new ZipArchive(File.Open(temp,FileMode.Open,FileAccess.ReadWrite),ZipArchiveMode.Update)) {
                var file=z.GetEntry("루트.txt");file.Delete();
                using(var s=z.CreateEntry("루트.txt").Open())s.WriteByte(8);
            }
        }),"내용이 다릅니다");
        Reject(()=>source.Repack(failure,5,new Job(),n=>{
            if(n==4)Zip(Directory.GetFiles(root,".moa-*.zip").Single(),"루트.txt");
        }),"항목 수");
        Reject(()=>source.Repack(failure,5,new Job(),n=>{
            if(n==4)File.WriteAllText(Directory.GetFiles(root,".moa-*.zip").Single(),"손상");
        }));
        Check(!File.Exists(failure) && before.SequenceEqual(File.ReadAllBytes(zip)),"실패 후 원본 보존");
        CheckClean(root);
        Console.WriteLine("단계별 취소, 충돌, 손상, 같은 길이의 변조, 누락, 원본 보존 통과");
        string bad=Path.Combine(root,"거부.zip");
        foreach(var names in new[]{new[]{"중복","중복"},new[]{"A","a"},new[]{"a","a/x"},new[]{"A/x","a/y"},new[]{"../위험"}}) {
            Zip(bad,names);
            Reject(()=>Archive.Open(bad,new Job()).Repack(failure,1,new Job()));
        }
        Zip(bad,"링크");
        using(var z=new ZipArchive(File.Open(bad,FileMode.Open,FileAccess.ReadWrite),ZipArchiveMode.Update))
            z.Entries[0].ExternalAttributes=(int)FileAttributes.ReparsePoint;
        Reject(()=>Archive.Open(bad,new Job()).Repack(failure,1,new Job()));
        foreach(var type in new[]{"zip","7z"}) {
            string locked=Path.Combine(root,"잠금."+type);
            Archive.Create(new[]{big},locked,1,new Job{Secret="test"});
            var enc=Archive.Open(locked,new Job{Secret="test"});
            Reject(()=>enc.Repack(failure,1,new Job()),"암호");
        }
        var inner=source.OpenInside(new Entry{Relative="내부.zip"},before,new Job());
        Reject(()=>inner.Repack(failure,5,new Job()),"내부");
        string split=Path.Combine(root,"분할.7z");
        Archive.Create(new[]{big},split,1,new Job(),256);
        Reject(()=>Archive.Open(split+".001",new Job()).Repack(failure,1,new Job()),"분할");
        File.SetLastWriteTimeUtc(zip,DateTime.UtcNow.AddMinutes(-3));
        Reject(()=>source.Repack(failure,1,new Job()),"변경");
        Check(!File.Exists(failure) && before.SequenceEqual(File.ReadAllBytes(zip)),"거부 후 원본 보존");
        CheckClean(root);
        Console.WriteLine("중복·위험 경로, 링크, 암호, 내부, 분할, 변경된 원본 거부 통과");
    }
    static int Main() {
        string root=Directory.CreateDirectory(Path.GetFullPath("build/repack-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Environment.SetEnvironmentVariable("TEMP",root);
            Environment.SetEnvironmentVariable("TMP",root);
            Test(root);return 0;
        } catch(Exception e){Console.WriteLine(e);return 1;}
        finally{Directory.Delete(root,true);}
    }
}
