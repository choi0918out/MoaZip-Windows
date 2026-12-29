using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Moa;
class Smoke {
    static void Assert(bool b,string msg) { if(!b) throw new Exception(msg); }
    static void Reject<T>(Action a) where T:Exception {
        try { a(); } catch(T) { return; }
        throw new Exception("Missing expected error "+typeof(T));
    }
    static int Main(){
        try { Run(); Console.WriteLine("PASS"); return 0; }
        catch(Exception ex){ Console.WriteLine(ex);return 1; }
    }
    static string Cli(string args) {
        using(var cli=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{
            FileName=Path.GetFullPath("vendor/7z.exe"),Arguments=args,UseShellExecute=false,RedirectStandardOutput=true,
            StandardOutputEncoding=System.Text.Encoding.UTF8,CreateNoWindow=true})){
            string text=cli.StandardOutput.ReadToEnd();
            cli.WaitForExit();Assert(cli.ExitCode==0,"official 7z: "+args);return text;
        }
    }
    static void CheckStorage(string root){
        Assert(Storage.Classify(17,0)==Medium.Nvme && Storage.Classify(11,0)==Medium.Ssd,"SSD modes");
        Assert(Storage.Classify(11,1)==Medium.Hdd && Storage.Classify(7,1)==Medium.Hdd,"HDD classification");
        Assert(Storage.Classify(14,0)==Medium.Unknown && Storage.Classify(8,1)==Medium.Unknown,"virtual");
        Assert(Storage.Classify(-1,-1)==Medium.Unknown && Storage.Classify(7,0)==Medium.Unknown,"missing or ambiguous");
        Assert(new Storage().Detect(@"\\offline\test")==Medium.Network,"network");
        Assert(Storage.Limit(new[]{Medium.Nvme,Medium.Hdd})==Medium.Hdd,"mixed HDD");
        Assert(Storage.Limit(new[]{Medium.Ssd,Medium.Nvme})==Medium.Ssd,"mixed SSD");
        Assert(Storage.Limit(new[]{Medium.Nvme,Medium.Unknown})==Medium.Unknown,"unknown");
        var kinds=new[]{Medium.Hdd,Medium.Ssd,Medium.Nvme,Medium.Network,Medium.Unknown};
        for(int i=0;i<kinds.Length;i++) {
            var route=new Storage{Kind=kinds[i]};
            var plan=new Plan{Threads=32};
            route.Adjust(plan,Speed.Custom,true);Assert(plan.Threads==32,"manual");
            route.Adjust(plan,Speed.Auto,true);Assert(plan.Threads==new[]{1,6,16,2,32}[i],"read limits");
            plan.Threads=32;route.Adjust(plan,Speed.Auto,false);Assert(plan.Threads==new[]{1,8,24,2,32}[i],"write limits");
            plan.Threads=1;route.Adjust(plan,Speed.Auto,false);Assert(plan.Threads==1,"CPU bound");
        }
        Assert(Storage.Location(@"D:\demo",Medium.Unknown)=="D:","drive fallback");
        Assert(Storage.Describe(new[]{"D:"},"D:")=="D:","duplicate drive");
        Assert(Storage.Describe(new[]{"C:"},"D:")=="C:  →  D:","separate drive");
        Assert(Transfer.Ratio(100,50,true)=="약 50%" && Transfer.Ratio(100,117,false)=="117%" &&
               Transfer.Ratio(0,5,false)=="—","compression ratio");
        var rate=new Rate();
        var frame=rate.Sample(0,0,0,0,5,null,"",false);
        Assert(frame.Percent==0 && frame.Remaining.Contains("계산"),"start");
        frame=rate.Sample(1,1048576,10485760,1,5,"file","",false);
        Assert(frame.Speed=="1 MB/s" && frame.Remaining=="9초" && frame.Percent==10,"rate");
        frame=rate.Sample(5,1048576,10485760,1,5,"file","",false);
        Assert(frame.Speed.Contains("대기") && frame.Remaining.Contains("계산"),"stall");
        frame=rate.Sample(6,10485760,10485760,5,5,"file","",true);
        Assert(frame.Percent==100 && frame.Remaining.Contains("마무리"),"finish");
        frame=new Rate().Sample(2,0,0,5,10,null,"",false);
        Assert(frame.Percent==50 && frame.Remaining.Contains("계산"),"empty items");
        // Exercise the sequential Rust path even on a test PC with only SSDs.
        var hdd=new Job{Route=new Storage{Kind=Medium.Hdd,Summary="HDD"},Meter=new Transfer()};
        string zip=Path.Combine(root,"sequential.zip");
        var source=Path.GetFullPath("README.md");
        var entry=new Entry{Source=source,Relative="README.md",Size=new FileInfo(source).Length};
        RustZip.Create(zip,new System.Collections.Generic.List<Entry>{entry},5,hdd);
        var archive=Archive.Open(zip,hdd);
        string stage=Directory.CreateDirectory(Path.Combine(root,"seq")).FullName;
        RustZip.Extract(zip,stage,archive.Items,hdd,65001);
        Assert(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(Path.Combine(stage,entry.Relative))),"HDD roundtrip");
        var volume=new Storage().Detect(root);
        Console.WriteLine("Detected {0}. Storage policies and speed/remaining-time estimates PASS",volume);
    }
    static void CheckPerformance(string root){
        var m=new Machine{Logical=32,Cores=16,TotalMB=16384,FreeMB=8000,Load=5};
        var settings=new Performance();
        Assert(settings.Choose(m,100,false).Threads==32 && settings.Choose(m,100,true).Threads==16,"auto");
        m.Load=95;Assert(settings.Choose(m,100,false).Threads==8,"busy");
        m.Low=8;m.Load=10;Assert(settings.Choose(m,100,false).Threads==28,"mixed");
        settings.Mode=Speed.Eco;Assert(settings.Choose(m,100,true).Threads==2,"eco");
        settings.Mode=Speed.Balanced;Assert(settings.Choose(m,100,true).Threads==16,"balanced");
        settings.Mode=Speed.Fast;Assert(settings.Choose(m,100,true).Threads==32,"fast");
        m.FreeMB=32;Assert(settings.Choose(m,100,false).Threads==4,"memory limit");
        m.Logical=1;Assert(settings.Choose(m,100,true).Threads==1,"one CPU");
        var prefs=Path.Combine(root,"perf.txt");
        File.WriteAllText(prefs,"4,-1,0");
        Assert(Performance.Load(prefs).Mode==Speed.Auto,"invalid preferences");
        settings=new Performance{Mode=Speed.Custom,Threads=4,MemoryMB=32};
        settings.Save(prefs);settings.Save(prefs);
        var j=new Job{Settings=Performance.Load(prefs),Meter=new Transfer()};
        string zip=Path.Combine(root,"many.zip");
        using(var z=new ZipArchive(File.Create(zip),ZipArchiveMode.Create)){
            for(int i=0;i<256;i++)using(var f=z.CreateEntry("shared/deep/"+i+".bin").Open()){
                f.WriteByte((byte)i);
                if(i%16==0)f.Write(new byte[1200000],0,1200000);
            }
        }
        var arch=Archive.Open(zip,j);
        int progress=0;
        j.Report=(pct,name)=>{Assert(pct>=progress && pct<=100,"progress");progress=pct;};
        string output=arch.Extract(Path.Combine(root,"many-out"),null,j);
        var frame=j.Meter.Read();
        Assert(frame.Percent==100 && frame.Count.StartsWith("256 / 256") && frame.Info.Contains("Rust ZIP"),"meter");
        Assert(progress==100 && j.LastPlan.Threads<=4 && j.LastPlan.MemoryMB<=32,"custom plan");
        for(int i=0;i<256;i++){
            byte[] data=File.ReadAllBytes(Path.Combine(output,"shared","deep",i+".bin"));
            Assert(data[0]==i && data.Length==(i%16==0?1200001:1),"shared folders");
        }
        progress=0;
        arch.Extract(null,null,j);
        Assert(progress==100,"parallel integrity");
        progress=0;
        var few=arch.Extract(Path.Combine(root,"few"),new uint[]{0,1,2},j);
        Assert(Directory.GetFiles(few,"*",SearchOption.AllDirectories).Length==3,"selected");
        var stop=new CancellationTokenSource();
        j.Token=stop.Token;j.Report=(pct,name)=>stop.Cancel();
        string cancel=Path.Combine(root,"many-cancel");
        Reject<OperationCanceledException>(()=>arch.Extract(cancel,null,j));
        Assert(!Directory.Exists(cancel) && !Directory.EnumerateDirectories(root,".moa-*").Any(),"cleanup");
        var old=arch.Items[100].Crc;
        arch.Items[100].Crc=old^1;
        Reject<InvalidDataException>(()=>arch.Extract(cancel,null,new Job{Settings=settings}));
        Assert(!Directory.Exists(cancel) && !Directory.EnumerateDirectories(root,".moa-*").Any(),"parallel corruption cleanup");
        arch.Items[100].Crc=old;
        settings.Threads=1;
        var single=new Job{Settings=settings};
        string serial=Path.Combine(root,"single.zip");
        Archive.Create(new[]{few},serial,5,single);
        Archive.Open(serial,single).Extract(null,null,single);
        Assert(single.LastPlan.Threads==1,"one thread");
        Console.WriteLine("Mode limits, RAM, shared folders, selection, cancellation, damage and progress PASS");
    }
    static void Run(){
        string tmp=Path.Combine(Environment.CurrentDirectory,"build","test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        CheckStorage(tmp);
        CheckPerformance(tmp);
        string src=Path.Combine(tmp,"자료 & data");
        Directory.CreateDirectory(src+"\\빈 폴더");
        File.WriteAllText(src+"\\한글 이름.txt","테스트");
        File.WriteAllText(src+"\\zero","");
        byte[] bytes=new byte[1024*1024+37]; new Random(1).NextBytes(bytes);
        File.WriteAllBytes(src+"\\test.bin",bytes);
        string alt=tmp+"\\@test.txt"; File.WriteAllText(alt,"hi");
        var files=new[]{src,alt};
        foreach(string ext in new[]{"zip","7z","tar","aes.zip","aes.7z"}) {
            Console.WriteLine("Testing "+ext);
            string output=tmp+"\\archive."+ext;
            var j=new Job{Meter=new Transfer(),Secret=ext=="aes.zip"?"pass #123":ext=="aes.7z"?"한글 암호":null};
            Archive.Create(files,output,5,j);
            var frame=j.Meter.Read();
            Console.WriteLine("{0} {1} {2}",frame.Info,frame.Volume,frame.Count);
            Assert(frame.Percent==100 && frame.Info.Contains(ext=="zip"?"Rust ZIP":"7-Zip"),"progress result");
            j.Meter=new Transfer();
            Reject<IOException>(()=>Archive.Create(files,output,5,j));
            var a=Archive.Open(output,j);
            Console.WriteLine(a.Items.Count+" entries");
            Assert(a.Items.Count==6,"wrong contents");
            var expected=Transfer.Ratio(a.Items.Sum(e=>e.Size),new FileInfo(output).Length,false);
            Assert(frame.Ratio==expected && frame.RatioLabel=="현재 압축률","written ratio "+frame.Ratio+" vs "+expected);
            Assert(a.UsesRust==(ext=="zip"),"engine dispatch: "+ext);
            if(ext=="aes.zip") Assert(Cli("l -slt -sccUTF-8 \""+output+"\"").Contains("AES-256"),"ZIP encryption format");
            if(ext=="aes.7z") Reject<NeedPassword>(()=>Archive.Open(output,new Job()));
            if(j.Secret==null) Cli("t -bso0 \""+output+"\"");
            a.Extract(null,null,j);
            if(j.Secret!=null) {
                Assert(a.Items.Any(e=>e.Encrypted),"not encrypted");
                Reject<NeedPassword>(()=>{var bad=new Job{Secret="wrong"};Archive.Open(output,bad).Extract(tmp+"\\wrong",null,bad);});
                Assert(!Directory.Exists(tmp+"\\wrong"),"failed output");
            }
            j.Meter=new Transfer();
            string path=a.Extract(tmp+"\\out",null,j);
            frame=j.Meter.Read();
            Assert(frame.Ratio==expected && frame.RatioLabel=="전체 압축률","read ratio");
            Console.WriteLine("Unpack {0} {1} {2}",frame.Info,frame.Volume,frame.Count);
            Assert(frame.Percent==100 && frame.Info.Contains(ext=="zip"?"Rust ZIP":"7-Zip"),"extract progress");
            Assert(File.ReadAllText(path+"\\자료 & data\\한글 이름.txt")=="테스트","Unicode");
            Assert(Directory.Exists(path+"\\자료 & data\\빈 폴더"),"empty dir");
            Assert(File.ReadAllBytes(path+"\\자료 & data\\test.bin").SequenceEqual(bytes),"binary");
            uint[] ids=a.Expand(a.Items.Where(e=>e.Name=="자료 & data"));
            Assert(ids.Length==5,"expand");
            string sub=a.Extract(tmp+"\\out",a.Expand(a.Items.Where(e=>e.Name=="한글 이름.txt")),j);
            Assert(Directory.GetFiles(sub,"*",SearchOption.AllDirectories).Length==1,"selection");
        }
        foreach(string fmt in new[]{"gz","bz2","xz"}) {
            var packed=tmp+"\\test.bin."+fmt;
            Cli("a -bso0 \""+packed+"\" \""+src+"\\test.bin\"");
            var a=Archive.Open(packed,new Job());
            a.Extract(null,null,new Job());
            var sub=a.Extract(tmp+"\\unpacked",null,new Job());
            Assert(File.ReadAllBytes(Directory.GetFiles(sub).Single()).SequenceEqual(bytes),fmt);
            Console.WriteLine(fmt+" passed");
        }
        if(File.Exists("build/manual.cab")) {
            var cab=Archive.Open("build/manual.cab",new Job());
            var cabPath=cab.Extract(tmp+"\\cab",null,new Job());
            Assert(File.ReadAllBytes(cabPath+"\\README.md").SequenceEqual(File.ReadAllBytes("README.md")),"CAB test");
            Console.WriteLine("cab passed");
        }
        string external=tmp+"\\external.zip";
        Cli("a -tzip -mx5 -mcu=on -bso0 \""+external+"\" \""+src+"\"");
        var extArchive=Archive.Open(external,new Job());
        Assert(extArchive.UsesRust,"7-Zip created ZIP should open with Rust");
        string extPath=extArchive.Extract(tmp+"\\from7zip",null,new Job());
        Assert(File.ReadAllBytes(extPath+"\\자료 & data\\test.bin").SequenceEqual(bytes),"read 7-Zip");
        string externalBzip=tmp+"\\bzip.zip";
        string plain=tmp+"\\plain.txt";
        File.WriteAllText(plain,new string('x',200000));
        Cli("a -tzip -mm=BZip2 -bso0 \""+externalBzip+"\" \""+plain+"\"");
        var runLegacy=Archive.Open(externalBzip,new Job());
        Assert(!runLegacy.UsesRust,"BZIP2 ZIP fallback");
        runLegacy.Extract(null,null,new Job());
        string special=tmp+"\\special.zip";
        using(var zip=new ZipArchive(File.Create(special),ZipArchiveMode.Create)) {
            using(var stream=zip.CreateEntry("a/b.txt").Open()) stream.Write(bytes,0,bytes.Length);
        }
        var nested=Archive.Open(special,new Job());
        Assert(nested.UsesRust,".NET ZIP");
        string nestedDir=nested.Extract(tmp+"\\nested",null,new Job());
        Assert(File.ReadAllBytes(nestedDir+"\\a\\b.txt").SequenceEqual(bytes),"implicit folders");
        Console.WriteLine("7-Zip, .NET ZIP and implicit folders passed");
        string huge=tmp+"\\multi-block.txt";
        using(var stream=File.Create(huge))for(int i=0;i<6;i++)stream.Write(bytes,0,bytes.Length);
        var rustStop=new CancellationTokenSource();
        var rustTask=new Job{Token=rustStop.Token,Report=(pct,name)=>rustStop.Cancel()};
        Reject<OperationCanceledException>(()=>Archive.Create(new[]{huge},tmp+"\\abort.zip",5,rustTask));
        Assert(!File.Exists(tmp+"\\abort.zip"),"cancelled Rust create");
        Archive.Create(new[]{huge},tmp+"\\stream.zip",1,new Job());
        var streaming=Archive.Open(tmp+"\\stream.zip",new Job());
        rustStop=new CancellationTokenSource();
        rustTask.Token=rustStop.Token;
        Reject<OperationCanceledException>(()=>streaming.Extract(tmp+"\\interrupted",null,rustTask));
        Assert(!Directory.Exists(tmp+"\\interrupted"),"cancelled Rust extract");
        Cli("t -bso0 \""+tmp+"\\stream.zip\"");
        Console.WriteLine("Rust streaming and cancellation passed");
        var unsafeZip=tmp+"\\marked.zip";
        Archive.Create(new[]{alt},unsafeZip,5,new Job());
        Archive.Mark(unsafeZip,"3");
        var marked=Archive.Open(unsafeZip,new Job()).Extract(tmp+"\\marked",null,new Job());
        Assert(Archive.ReadZone(Path.Combine(marked,"@test.txt"))=="3","zone preservation");
        var corrupt=tmp+"\\damaged.zip";
        Archive.Create(new[]{src+"\\test.bin"},corrupt,0,new Job());
        using(var f=File.Open(corrupt,FileMode.Open,FileAccess.ReadWrite)) {
            f.Position=500; int b=f.ReadByte(); f.Position=500;f.WriteByte((byte)(b^1));
        }
        var broken=Archive.Open(corrupt,new Job());
        Reject<InvalidDataException>(()=>broken.Extract(null,null,new Job()));
        Reject<InvalidDataException>(()=>broken.Extract(tmp+"\\damaged",null,new Job()));
        Assert(!Directory.Exists(tmp+"\\damaged"),"damaged file published");
        Console.WriteLine("zone + CRC passed");
        var stop=new CancellationTokenSource();
        var stopJob=new Job{Token=stop.Token,Report=(pct,name)=>stop.Cancel()};
        Reject<OperationCanceledException>(()=>Archive.Create(files,tmp+"\\stopped.7z",1,stopJob));
        Assert(!File.Exists(tmp+"\\stopped.7z"),"cancelled output published");
        Console.WriteLine("cancel passed");
        string split=tmp+"\\split.7z";
        Archive.Create(files,split,1,new Job(),180000);
        var multi=Archive.Open(split+".001",new Job());
        var extracted=multi.Extract(tmp+"\\multiple",null,new Job());
        Assert(File.ReadAllBytes(extracted+"\\자료 & data\\test.bin").SequenceEqual(bytes),"split roundtrip");
        var cli=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{
            FileName=Path.GetFullPath("vendor/7z.exe"),Arguments="t -bso0 \""+split+".001\"",UseShellExecute=false});
        cli.WaitForExit();Assert(cli.ExitCode==0,"external 7z split test");
        File.Delete(split+".003");
        Reject<InvalidDataException>(()=>Archive.Open(split+".001",new Job()));
        Console.WriteLine("split + external verification passed");
        foreach(string name in new[]{"sample.rar","sample5.rar"}) {
            string file=Path.Combine("build",name);
            if(!File.Exists(file)) { Console.WriteLine("SKIP "+file); continue; }
            Console.WriteLine(name);
            var a=Archive.Open(file,new Job());
            a.Extract(null,null,new Job());
            var path=a.Extract(tmp+"\\rar",a.Expand(a.Items.Where(x=>x.Name.EndsWith(".txt"))),new Job());
            Assert(Directory.GetFiles(path,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length)==15498,"rar content");
        }
        foreach(string bad in new[]{@"..\evil","D:\\drive","a:b",@"\\server\bad","NUL.txt","COM1",@"ok\.. \bad","x."})
            Reject<InvalidDataException>(()=>Archive.Validate(bad));
        string escape=tmp+"\\escape.zip";
        using(var z=new ZipArchive(File.Create(escape),ZipArchiveMode.Create)) z.CreateEntry("../escape.txt");
        Reject<InvalidDataException>(()=>Archive.Open(escape,new Job()));
        var ct=new CancellationTokenSource(); ct.Cancel();
        Reject<OperationCanceledException>(()=>Archive.Create(files,tmp+"\\cancel.zip",5,new Job{Token=ct.Token}));
        Assert(!Directory.EnumerateFileSystemEntries(tmp,".moa-*").Any(),"residue");
        Console.WriteLine(tmp);
        Directory.Delete(tmp,true);
    }
}
