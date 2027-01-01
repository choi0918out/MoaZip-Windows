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
    static void ExtraZip(string root) {
        string file=Path.Combine(root,"외부.zip"),failure=Path.Combine(root,"실패.zip");
        foreach(string kind in new[]{"JPG","PNG","WebP"}) {
            var prefix=RepackSample.Image(kind,fakeHeader:true);
            Zip(file,"자료/한글.txt","빈 폴더/");
            RepackSample.Wrap(file,prefix,kind=="JPG"?new byte[0]:new byte[]{11,22,33});
            Archive.Mark(file,"3");
            var before=File.ReadAllBytes(file);
            var source=Archive.Open(file,new Job());
            var layout=source.InspectRepack(new Job());
            Check(layout.Image==kind && layout.Prefix==prefix.Length && layout.Tail==(kind=="JPG"?0:3),kind+" 경계");
            foreach(string suffix in new[]{"유지.zip","제외.7z","제외.zip"}) {
                bool keep=suffix=="유지.zip";
                string target=Path.Combine(root,kind+suffix);
                long size=source.Repack(target,9,new Job(),keepImage:keep,expected:layout);
                var bytes=File.ReadAllBytes(target);
                Check(bytes.Length==size && Archive.ReadZone(target)=="3" && before.SequenceEqual(File.ReadAllBytes(file)),"크기, 출처, 원본 보존");
                var result=Archive.Open(target,new Job());
                var after=result.InspectRepack(new Job());
                Check(after.Prefix==(keep?prefix.Length:0) && after.Tail==0 && after.Image==(keep?kind:null),"새 압축 파일 경계");
                if(keep)Check(bytes.Take(prefix.Length).SequenceEqual(prefix),"이미지 보존");
                string outDir=result.Extract(target+" 검사",null,new Job());
                Check(result.Items.Count==3 && Directory.Exists(Path.Combine(outDir,"빈 폴더")) &&
                    File.ReadAllBytes(Path.Combine(outDir,@"자료\한글.txt")).Single()==7,"내부 항목");
            }
            Reject(()=>source.Repack(failure+".7z",9,new Job()),"ZIP");
            Reject(()=>source.Repack(failure,9,new Job(),n=>{
                if(n==4)using(var f=File.Open(Directory.GetFiles(root,".moa-*.zip").Single(),FileMode.Open,FileAccess.ReadWrite)) {
                    f.Position=prefix.Length/2;f.WriteByte((byte)(prefix[prefix.Length/2]^1));
                }
            }),"이미지");
            using(var cancel=new CancellationTokenSource()) {
                Reject(()=>source.Repack(failure,9,new Job{Token=cancel.Token},n=>{if(n==4)cancel.Cancel();}));
                Check(cancel.IsCancellationRequested,"결합 후 취소");
            }
            Check(!File.Exists(failure) && before.SequenceEqual(File.ReadAllBytes(file)),"실패·취소 시 원본 보존");
            CheckClean(root);
            var broken=(byte[])before.Clone();
            int body=prefix.Length+30+BitConverter.ToUInt16(before,prefix.Length+26)+BitConverter.ToUInt16(before,prefix.Length+28);
            broken[body]^=0xff;
            File.WriteAllBytes(file,broken);
            Reject(()=>Archive.Open(file,new Job()).Repack(failure,9,new Job()));
            Check(!File.Exists(failure) && broken.SequenceEqual(File.ReadAllBytes(file)),"손상된 ZIP 거부");
            CheckClean(root);
            before[kind=="WebP"?4:prefix.Length-1]^=1;
            File.WriteAllBytes(file,before);
            var changed=Archive.Open(file,new Job());
            Check(changed.InspectRepack(new Job()).Image==null,"잘못된 이미지 끝");
            Reject(()=>changed.Repack(failure,9,new Job(),expected:layout),"변경");
            Console.WriteLine(kind+" "+prefix.Length+"바이트 · 보존, 제외 ZIP·7Z, 이미지 변조·손상 거부, 취소 통과");
        }
        foreach(int start in new[]{0,9,12}) {
            Zip(file,"안녕");
            RepackSample.Wrap(file,new byte[start],start==9?new byte[0]:new byte[]{1,2,3});
            var source=Archive.Open(file,new Job());
            var layout=source.InspectRepack(new Job());
            Check(layout.Prefix==start && layout.Image==null && layout.Tail==(start==9?0:3),"일반 부가 데이터");
            string target=Path.Combine(root,"제외"+start+".zip");
            source.Repack(target,5,new Job());
            Check(!Archive.Open(target,new Job()).InspectRepack(new Job()).Extra,"일반 부가 데이터 제외");
        }
        Zip(file,"첫째");
        var first=File.ReadAllBytes(file);
        Zip(file,"둘째");
        RepackSample.Wrap(file,first);
        Reject(()=>Archive.Open(file,new Job()).Repack(failure,1,new Job()));
        Zip(file,"a");
        RepackSample.Wrap(file,new byte[]{80,75,7,8});
        Reject(()=>Archive.Open(file,new Job()).Repack(failure,1,new Job()));
        string other=Path.Combine(root,"외부.7z");
        Archive.Create(new[]{file},other,1,new Job());
        RepackSample.Wrap(other,new byte[12]);
        Reject(()=>Archive.Open(other,new Job()).Repack(failure,1,new Job()));
        Check(!File.Exists(failure),"외부 데이터가 붙은 다른 형식 거부");
        CheckClean(root);
        Console.WriteLine("ZIP 앞뒤 부가 데이터 제외, 다중 ZIP·분할 표시·비ZIP 예외 거부 통과");
    }
    static void Test(string root) {
        ExtraZip(root);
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
            RepackSample.Wrap(bad,RepackSample.Image("PNG"));
            Reject(()=>Archive.Open(bad,new Job()).Repack(failure,1,new Job()));
        }
        Zip(bad,"링크");
        using(var z=new ZipArchive(File.Open(bad,FileMode.Open,FileAccess.ReadWrite),ZipArchiveMode.Update))
            z.Entries[0].ExternalAttributes=(int)FileAttributes.ReparsePoint;
        Reject(()=>Archive.Open(bad,new Job()).Repack(failure,1,new Job()));
        RepackSample.Wrap(bad,RepackSample.Image("PNG"));
        Reject(()=>Archive.Open(bad,new Job()).Repack(failure,1,new Job()));
        foreach(var type in new[]{"zip","7z"}) {
            string locked=Path.Combine(root,"잠금."+type);
            Archive.Create(new[]{big},locked,1,new Job{Secret="test"});
            var enc=Archive.Open(locked,new Job{Secret="test"});
            Reject(()=>enc.Repack(failure,1,new Job()),"암호");
            if(type=="zip") {
                RepackSample.Wrap(locked,RepackSample.Image("PNG"));
                Reject(()=>Archive.Open(locked,new Job{Secret="test"}).Repack(failure,1,new Job()),"암호");
            }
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
    static void NewCover(string root) {
        var data=Path.Combine(root,"사진 설명.txt");
        File.WriteAllText(data,"모아집 표지 검사");
        var files=new[]{data};
        var failure=Path.Combine(root,"중단.zip");
        foreach(var ext in new[]{".jpg",".jpeg",".png",".webp"}) {
            string kind=ext==".png"?"PNG":ext==".webp"?"WebP":"JPG";
            byte[] bytes=RepackSample.Image(kind,true);
            string cover=Path.Combine(root,"표지"+ext);
            File.WriteAllBytes(cover,bytes);
            Archive.Mark(cover,"3");
            var thumb=RustZip.PreviewImage(new CoverSource(cover),new Job());
            Check(thumb.Width==(kind=="WebP"?1:3) && thumb.Height==(kind=="WebP"?1:2),"작은 이미지 미리보기");
            foreach(string suffix in new[]{".zip",ext}) {
                string dest=Path.Combine(root,ext.Substring(1)+"-결과"+suffix);
                string secret=suffix==".zip"?null:"test123";
                Archive.CreateWithImage(files,dest,5,new Job{Secret=secret,Meter=new Transfer()},cover);
                Check(File.ReadAllBytes(dest).Take(bytes.Length).SequenceEqual(bytes) && Archive.ReadZone(dest)=="3","표지 및 출처");
                Check(Archive.Open(dest,new Job()).Items.Single().Encrypted==(secret!=null),"암호 설정");
                if(suffix!= ".zip") {
                    Reject(()=>Archive.CreateWithImage(files,failure,5,new Job(),dest),"뒤에");
                    File.Move(dest,dest=Path.ChangeExtension(dest,".변경.zip"));
                }
                var result=Archive.Open(dest,new Job());
                result.Extract(null,null,new Job{Secret=secret});
                var dir=result.Extract(dest+"-풀기",null,new Job{Secret=secret});
                Check(File.ReadAllText(Path.Combine(dir,Path.GetFileName(data)))==File.ReadAllText(data),"내부 파일");
                if(secret==null)Check(result.InspectRepack(new Job()).Image==kind,"형식 인식");
            }
            Check(File.ReadAllBytes(cover).SequenceEqual(bytes),"표지 원본");
            Reject(()=>Archive.CreateWithImage(files,cover,5,new Job(),cover));
            Reject(()=>Archive.CreateWithImage(files,failure+".7z",5,new Job(),cover));
            File.WriteAllBytes(cover,bytes.Take(bytes.Length-1).ToArray());
            Reject(()=>Archive.CreateWithImage(files,failure,5,new Job(),cover));
            File.WriteAllBytes(cover,RepackSample.Image(kind=="PNG"?"JPG":"PNG"));
            Reject(()=>Archive.CreateWithImage(files,failure,5,new Job(),cover));
            File.WriteAllBytes(cover,bytes);
            CheckClean(root);
        }
        string image=Path.Combine(root,"표지.jpg");
        foreach(int stage in new[]{1,2,3,4})using(var cancel=new CancellationTokenSource()) {
            Reject(()=>Archive.CreateWithImage(files,failure,5,new Job{Token=cancel.Token},image,n=>{if(n==stage)cancel.Cancel();}));
            Check(cancel.IsCancellationRequested && !File.Exists(failure),"결합 취소");
            CheckClean(root);
        }
        foreach(bool corruptImage in new[]{false,true}) {
            Reject(()=>Archive.CreateWithImage(files,failure,5,new Job(),image,n=>{
                if(n!=3)return;
                string temp=Directory.GetFiles(root,".moa-*.zip").Single();
                var bytes=File.ReadAllBytes(temp);
                bytes[corruptImage?17:bytes.Length-22]^=1;
                File.WriteAllBytes(temp,bytes);
            }));
            Check(!File.Exists(failure),"결합 검증 실패");
            CheckClean(root);
        }
        // A complete ZIP inside JPEG comments must not be chosen as the payload.
        string fake=Path.Combine(root,"가짜.zip"),large=Path.Combine(root,"큰 사진.jpg");
        Zip(fake,"다른.txt");
        using(var stream=File.Create(large)) {
            byte[] jpg=File.ReadAllBytes(image),inner=File.ReadAllBytes(fake);
            stream.Write(jpg,0,2);
            var comment=new byte[60000];
            comment[0]=255;comment[1]=254;comment[2]=234;comment[3]=94;
            Array.Copy(inner,0,comment,4,inner.Length);
            for(int i=0;i<32;i++)stream.Write(comment,0,comment.Length);
            stream.Write(jpg,2,jpg.Length-2);
        }
        string largeZip=large+".zip";
        Archive.CreateWithImage(files,largeZip,1,new Job(),large);
        var largeResult=Archive.Open(largeZip,new Job());
        Check(largeResult.Items.Single().Name==Path.GetFileName(data) &&
            largeResult.InspectRepack(new Job()).Prefix==new FileInfo(large).Length,"이미지 안의 ZIP 무시");
        largeResult.Repack(largeZip+".zip",5,new Job());
        Check(Archive.Open(largeZip+".zip",new Job()).Items.Single().Name==Path.GetFileName(data),"큰 이미지 다시 압축");
        var edit=largeResult.PlanEdit("",new[]{fake},null,CancellationToken.None);
        largeResult=largeResult.CommitEdit(edit,DuplicateAction.Rename,5,new Job());
        var prefix=File.ReadAllBytes(large);
        Check(largeResult.Items.Count==2 && prefix.SequenceEqual(File.ReadAllBytes(largeZip).Take(prefix.Length)) &&
            Archive.Open(largeZip,new Job()).Items.Any(x=>x.Name==Path.GetFileName(fake)),"큰 이미지 안의 가짜 ZIP을 유지하며 편집");
        var selected=new CoverSource(image);
        File.WriteAllBytes(image,new byte[]{255,216,255,217});
        Reject(()=>RustZip.PreviewImage(selected,new Job()),"변경");
        Reject(()=>Archive.CreateCovered(files,failure,5,new Job(),selected,null),"변경");
        Reject(()=>Archive.CreateWithImage(files,failure,5,new Job(),image));
        Check(!File.Exists(failure),"변경 감지");
        CheckClean(root);
        Console.WriteLine("새 압축 JPG/JPEG·PNG·WebP 원본, 확장자 변경, 암호, 출처, 추출, 손상·취소·충돌 검사 통과");
    }
    static void Attach(string folder) {
        string root=Directory.CreateDirectory(Path.Combine(folder,"기존 압축")).FullName;
        string file=Path.Combine(root,"문서.txt"),jpg=Path.Combine(root,"표지.jpg"),png=Path.Combine(root,"변경.png");
        File.WriteAllText(file,"원본 파일");
        var first=RepackSample.Image("JPG",true);
        var next=RepackSample.Image("PNG");
        File.WriteAllBytes(jpg,first);File.WriteAllBytes(png,next);
        Archive.Mark(jpg,"3");
        var photo=new CoverSource(jpg);
        foreach(string suffix in new[]{".zip",".7z"})foreach(string password in new[]{null,"secret"}) {
            string stem=Path.Combine(root,(password==null?"일반":"암호")+suffix);
            Archive.Create(new[]{file},stem,1,new Job{Secret=password});
            Archive.Mark(stem,"4");
            var before=File.ReadAllBytes(stem);
            var source=Archive.Open(stem,new Job{Secret=password});
            string target=stem+"-표지"+suffix,changed=stem+"-교체.png";
            source.AttachCover(target,photo,new Job{Secret=password,Meter=new Transfer()});
            Check(first.Concat(before).SequenceEqual(File.ReadAllBytes(target)) && Archive.ReadZone(target)=="4","이미지+원본 바이트, 출처");
            var covered=Archive.Open(target,new Job{Secret=password});
            if(suffix==".7z")Check(covered.EditLimit!="" && covered.RepackLimit!="","이미지 7Z 보호");
            covered.AttachCover(changed,new CoverSource(png),new Job{Secret=password});
            Check(Archive.ImageArchive(changed) && next.Concat(before).SequenceEqual(File.ReadAllBytes(changed)) &&
                before.SequenceEqual(File.ReadAllBytes(stem)) && first.Concat(before).SequenceEqual(File.ReadAllBytes(target)),"기존 표지 교체");
            foreach(string ext in new[]{suffix,".jpg"}) {
                string created=stem+"-신규"+ext;
                Archive.CreateCovered(new[]{file},created,1,new Job{Secret=password},photo,null,suffix==".7z");
                foreach(string path in new[]{created,ext==suffix?target:changed}) {
                    var result=Archive.Open(path,new Job{Secret=password});
                    Check(result.CoverExtension==suffix && result.Items.Single().Name=="문서.txt","형식·항목");
                    result.Extract(null,null,new Job{Secret=password});
                    var dir=result.Extract(path+"-풀기",null,new Job{Secret=password});
                    Check(File.ReadAllText(Path.Combine(dir,"문서.txt"))=="원본 파일","추출");
                }
            }
            if(password!=null)continue;
            string failure=stem+"-실패"+suffix;
            Reject(()=>source.AttachCover(stem,photo,new Job()));
            Reject(()=>source.AttachCover(target,photo,new Job()));
            Reject(()=>source.AttachCover(failure,new CoverSource(changed),new Job()),"뒤에");
            foreach(int stop in new[]{1,2,3})using(var cancel=new CancellationTokenSource()) {
                Reject(()=>covered.AttachCover(failure,photo,new Job{Token=cancel.Token},n=>{if(n==stop)cancel.Cancel();}));
                Check(cancel.IsCancellationRequested,"단계별 취소");
                CheckClean(root);
            }
            Reject(()=>source.AttachCover(failure,photo,new Job(),n=>{
                if(n!=2)return;
                var temp=Directory.GetFiles(root,".moa-*").Single();
                var b=File.ReadAllBytes(temp);b[b.Length-1]^=1;File.WriteAllBytes(temp,b);
            }),"원본과 다릅니다");
            string bad=stem+"-부가"+suffix;
            foreach(var bytes in new[]{new byte[5].Concat(before),before.Concat(new byte[3]),first.Concat(next).Concat(before)}) {
                File.WriteAllBytes(bad,bytes.ToArray());
                Reject(()=>Archive.Open(bad,new Job()).AttachCover(failure,photo,new Job()));
            }
            var stamp=File.GetLastWriteTimeUtc(stem);
            File.Move(stem,stem+".bak");File.WriteAllBytes(stem,before);File.SetLastWriteTimeUtc(stem,stamp);
            Reject(()=>source.AttachCover(failure,photo,new Job()),"변경");
            Check(!File.Exists(failure),"실패 시 출력 금지");
            CheckClean(root);
        }
        var selected=new CoverSource(png);
        File.WriteAllBytes(png,new byte[1]);
        Reject(()=>Archive.Open(Path.Combine(root,"일반.zip"),new Job()).AttachCover(png+".zip",selected,new Job()),"변경");
        CheckClean(root);
        Console.WriteLine("ZIP·7Z 신규 및 기존 이미지 붙이기·교체, 바이트 보존, 암호, 출처, 추출, 취소·변조·부가 데이터 거부 통과");
    }
    static int Main() {
        string root=Directory.CreateDirectory(Path.GetFullPath("build/repack-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Environment.SetEnvironmentVariable("TEMP",root);
            Environment.SetEnvironmentVariable("TMP",root);
            Attach(root);NewCover(root);Test(root);return 0;
        } catch(Exception e){Console.WriteLine(e);return 1;}
        finally{Directory.Delete(root,true);}
    }
}
