using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.IO.Compression;
using Moa;

class QuickTest {
    static void Check(bool ok,string title){if(!ok)throw new Exception(title);}
    static void Expect(string folder,string name,string data) {
        Check(File.ReadAllText(Path.Combine(folder,name))==data,name);
    }
    static void CheckConflicts(string root) {
        var target=Directory.CreateDirectory(Path.Combine(root,"충돌")).FullName;
        var source=Directory.CreateDirectory(Path.Combine(root,"원본","충돌")).FullName;
        var output=Directory.CreateDirectory(Path.Combine(target,"묶음","충돌")).FullName;
        var options=new OperationDefaults{PackFolder=source,ExtractFolder=target,Format=3,Level=4,Mode=ExtractMode.Smart,Conflict=DuplicateAction.Ask,Finish=2};
        string config=Path.Combine(root,"ops.txt");
        options.Save(config);
        options=OperationDefaults.Load(config);
        Check(options.PackFolder==source && options.ExtractFolder==target && options.Mode==ExtractMode.Smart &&
            options.QuickLevel("zst")==9 && !options.OpenAfter(false),"Save defaults");
        File.WriteAllText(config,"0,0,0,2,0\nINVALID\n-");
        Check(OperationDefaults.Load(config).Conflict==DuplicateAction.Rename,"Invalid path fallback");
        Check(new OperationDefaults().QuickLevel("lz4")==1 && new OperationDefaults().OpenAfter(false),"Safe defaults");
        string path=Path.Combine(target,"묶음.zip");
        string first=Path.Combine(output,"하나.txt");
        foreach(var name in new[]{"하나.txt","둘.txt"})
            File.WriteAllText(Path.Combine(source,name),"new");
        File.WriteAllText(first,"old");
        File.WriteAllText(Path.Combine(output,"유지.txt"),"other");
        Archive.Create(new[]{source},path,1,new Job());
        var a=Archive.Open(path,new Job());
        var skip=new OutputPlan{Action=DuplicateAction.Skip};
        a.ExtractBeside(ExtractMode.Folder,new Job{Output=skip});
        Check(skip.Skipped==1,"Skip one");
        Expect(output,"하나.txt","old");Expect(output,"둘.txt","new");
        var overwrite=new OutputPlan{Action=DuplicateAction.Replace};
        a.ExtractBeside(ExtractMode.Folder,new Job{Output=overwrite});
        Check(overwrite.Replaced==2,"Merge two");
        Expect(output,"하나.txt","new");Expect(output,"유지.txt","other");
        int asks=0;
        var ask=new OutputPlan{Action=DuplicateAction.Ask};
        ask.Choose=(src,dest)=>{asks++;return ask.Action=DuplicateAction.Rename;};
        a.ExtractBeside(ExtractMode.Folder,new Job{Output=ask});
        Check(asks==1 && ask.Renamed==2,"Apply to all");
        Expect(output,"하나 (2).txt","new");Expect(output,"둘 (2).txt","new");
        var abort=new OutputPlan{Action=DuplicateAction.Ask,Choose=(src,dest)=>{throw new OperationCanceledException();}};
        try {a.ExtractBeside(ExtractMode.Folder,new Job{Output=abort});throw new Exception("Abort ignored");}
        catch(OperationCanceledException){}
        File.SetAttributes(first,FileAttributes.ReadOnly);
        try {
            try {a.ExtractBeside(ExtractMode.Folder,new Job{Output=new OutputPlan{Action=DuplicateAction.Replace}});throw new Exception("Read-only changed");}
            catch(IOException){}
        }finally {File.SetAttributes(first,FileAttributes.Normal);}
        string self=Path.Combine(target,"자기.zip");
        using(var zip=new ZipArchive(File.Create(self),ZipArchiveMode.Create)) {
            foreach(string name in new[]{"자기.zip","묶음.zip","분할.7z.002","폴더"})using(var s=zip.CreateEntry(name).Open())s.WriteByte(42);
        }
        File.WriteAllText(Path.Combine(target,"분할.7z.002"),"part");
        Directory.CreateDirectory(Path.Combine(target,"폴더"));
        var safe=new OutputPlan{Action=DuplicateAction.Replace,Inputs=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase){path,Path.Combine(target,"분할.7z.001")}};
        Archive.Open(self,new Job()).ExtractBeside(ExtractMode.Here,new Job{Output=safe});
        Check(safe.Renamed==4 && safe.Replaced==0 && Directory.Exists(Path.Combine(target,"폴더")),"Protected archive and directory");
        Expect(target,"분할.7z.002","part");
        Archive.Open(self,new Job()).Extract(null,null,new Job());
        Archive.Open(path,new Job()).Extract(null,null,new Job());
        Check(!Directory.EnumerateFileSystemEntries(target,".moa-*").Any(),"Cleanup on cancel/failure");
        Console.WriteLine("Defaults, skip, merge, replace, ask, cancel, read-only, source and volume protection PASS");
    }
    static void CheckPreview(string root) {
        var dir=Directory.CreateDirectory(Path.Combine(root,"preview")).FullName;
        var text=Path.Combine(dir,"노트.txt");
        string sample=String.Concat(Enumerable.Repeat("일정표 테스트\n",50000));
        File.WriteAllText(text,sample);
        var empty=Path.Combine(dir,"빈 파일.txt");File.WriteAllText(empty,"");
        var binary=Path.Combine(dir,"파일.exe");
        File.WriteAllText(binary,"never execute");
        foreach(string suffix in new[]{"zip","7z","tar","tar.zst","tar.lz4","aes.zip","aes.7z"}) {
            var file=Path.Combine(dir,"검사."+suffix);
            string key=suffix.StartsWith("aes")?"sample-only":null;
            Archive.Create(new[]{text,empty,binary},file,1,new Job{Secret=key});
            var a=Archive.Open(file,new Job{Secret=key});
            var item=a.Items.Single(x=>x.Name=="노트.txt");
            var data=a.PreviewBytes(item,new Job{Secret=key});
            Check(PreviewData.Decode(item,data).Body==sample,"Preview decode "+suffix);
            Check(a.PreviewBytes(a.Items.Single(x=>x.Size==0),new Job{Secret=key}).Length==0,"Empty preview");
            Check(PreviewData.Kind(a.Items.Single(x=>x.Name=="파일.exe"))==PreviewKind.None,"Executable preview");
            if(key!=null) {
                try {a.PreviewBytes(item,new Job{Secret="wrong"});throw new Exception("Wrong password accepted");}
                catch(NeedPassword){}
            }
            if(suffix=="tar.zst" || suffix=="tar.lz4")continue;
            var outer=Path.Combine(dir,"묶음-"+suffix+".zip");
            Archive.Create(new[]{file},outer,1,new Job());
            var container=Archive.Open(outer,new Job());
            var member=container.Items.Single();
            var inner=container.OpenInside(member,container.PreviewBytes(member,new Job()),new Job{Secret=key});
            Check(inner.FileName==outer && inner.InnerName==member.Name,"Source identity");
            var chosen=inner.Items.Single(x=>x.Name=="노트.txt");
            Check(inner.PreviewBytes(chosen,new Job{Secret=key}).SequenceEqual(data),"Inner preview "+suffix);
            string output=inner.Extract(Path.Combine(dir,"해제-"+suffix),new[]{chosen.Id},new Job{Secret=key});
            Check(Directory.GetFiles(output).Length==1 && File.ReadAllText(Path.Combine(output,"노트.txt"))==sample,"Inner extraction");
        }
        var cp=new Entry{Relative="한글.txt"};
        Check(PreviewData.Decode(cp,System.Text.Encoding.GetEncoding(949).GetBytes("한글")).Body=="한글","CP949");
        try {PreviewData.Check(new Entry{Relative="huge.zip",Size=65L*1024*1024});throw new Exception("Large preview accepted");}
        catch(IOException){}
        Console.WriteLine("Memory preview, inner ZIP, 7Z, TAR, AES, empty, CP949, ZST, LZ4, selected output PASS");
    }
    static void Run(string root) {
        string sample=Path.Combine(root,"1.txt");
        File.WriteAllText(sample,"one");
        foreach(var ext in new[]{"zip","7z"}) {
            string dest=ExplorerAction.Destination(sample,ext);
            Check(dest==Path.Combine(root,"1."+ext),"Same stem");
            Archive.Create(new[]{sample},dest,1,new Job());
            Check(Archive.Open(dest,new Job()).Items.Single().Name=="1.txt","Original file name");
            Check(ExplorerAction.Destination(sample,ext)==Path.Combine(root,"1 (2)."+ext),"Quick name collision");
        }
        CheckPreview(root);
        CheckConflicts(root);
        string source=Directory.CreateDirectory(Path.Combine(root,"원본")).FullName;
        string folder=Directory.CreateDirectory(Path.Combine(source,"사진 모음")).FullName;
        string item=Path.Combine(source,"문서 & 메모.txt"),inner=Path.Combine(folder,"파일.txt");
        File.WriteAllText(item,"document");File.WriteAllText(inner,"nested");
        foreach(var type in new[]{"zip","7z","zst","lz4"}) {
            string dir=Directory.CreateDirectory(Path.Combine(root,type)).FullName;
            string path=Path.Combine(dir,Path.GetFileName(ExplorerAction.Destination(folder,type)));
            Archive.Create(new[]{folder},path,1,new Job());
            var arc=Archive.Open(path,new Job());
            string result=arc.ExtractBeside(ExtractMode.Smart,new Job());
            Check(Path.GetFileName(result)=="사진 모음","Smart folder");
            Expect(result,"파일.txt","nested");
            File.WriteAllText(Path.Combine(result,"파일.txt"),"keep");
            string copy=arc.ExtractBeside(ExtractMode.Smart,new Job());
            Check(Path.GetFileName(copy)=="사진 모음 (2)","Folder collision");
            Expect(result,"파일.txt","keep");Expect(copy,"파일.txt","nested");
            string wrapped=arc.ExtractBeside(ExtractMode.Folder,new Job());
            Expect(wrapped,@"사진 모음\파일.txt","nested");
            string single=Path.Combine(dir,Path.GetFileName(ExplorerAction.Destination(item,type)));
            Archive.Create(new[]{item},single,1,new Job());
            var file=Archive.Open(single,new Job());
            string first=file.ExtractBeside(ExtractMode.Smart,new Job());
            Check(first==Path.Combine(dir,Path.GetFileName(item)),"Smart single "+type);
            File.WriteAllText(first,"original");
            Check(file.ExtractBeside(ExtractMode.Here,new Job())==Path.Combine(dir,"문서 & 메모 (2).txt"),"File collision");
            Expect(dir,"문서 & 메모.txt","original");Expect(dir,"문서 & 메모 (2).txt","document");
            Console.WriteLine(type+" smart file, single directory, folder and collision PASS");
        }
        string zip=Path.Combine(root,"묶음.zip");
        Archive.Create(new[]{folder,item},zip,1,new Job());
        var many=Archive.Open(zip,new Job());
        string grouped=many.ExtractBeside(ExtractMode.Smart,new Job());
        Check(grouped==Path.Combine(root,"묶음"),"Multiple roots");
        Expect(grouped,@"사진 모음\파일.txt","nested");Expect(grouped,Path.GetFileName(item),"document");
        many.ExtractBeside(ExtractMode.Here,new Job());many.ExtractBeside(ExtractMode.Here,new Job());
        Expect(root,@"사진 모음 (2)\파일.txt","nested");Expect(root,"문서 & 메모 (2).txt","document");
        Check(Archive.FolderName("묶음.7z.001")=="묶음" && Archive.FolderName("묶음.tar.zst")=="묶음","Multipart names");
        string implicitDir=Path.Combine(root,"암시.zip");
        using(var zipFile=new ZipArchive(File.Create(implicitDir),ZipArchiveMode.Create)){
            using(var output=zipFile.CreateEntry("implicit/sub/test").Open())output.WriteByte(12);
        }
        var implicitArc=Archive.Open(implicitDir,new Job());
        string implicitPath=implicitArc.ExtractBeside(ExtractMode.Smart,new Job());
        Check(Path.GetFileName(implicitPath)=="implicit" && File.Exists(Path.Combine(implicitPath,@"sub\test")),"Implicit folder");
        var cancel=new CancellationToken(true);
        try {many.ExtractBeside(ExtractMode.Here,new Job{Token=cancel});throw new Exception("Cancel ignored");}
        catch(OperationCanceledException){}
        Check(!Directory.EnumerateFileSystemEntries(root,".moa-*").Any(),"Stage");
        Check(!File.Exists(Path.Combine(root,"문서 & 메모 (3).txt")),"Cancel published files");
        Console.WriteLine("Multiple roots, compound extensions, implicit folders and cancellation PASS");
    }
    static int Main() {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","quick-"+Guid.NewGuid().ToString("N"))).FullName;
        try{Run(root);return 0;}
        catch(Exception e){Console.WriteLine(e);return 1;}
        finally{Directory.Delete(root,true);}
    }
}
