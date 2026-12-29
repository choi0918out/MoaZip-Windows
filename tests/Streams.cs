using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Text;
using Moa;

class Streams {
    static string root;
    static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    static void Reject(Action run){
        try{run();}catch(InvalidDataException){return;}catch(IOException){return;}
        throw new Exception("Invalid archive accepted");
    }
    static void Cli(string tool,string args) {
        using(var p=Process.Start(new ProcessStartInfo{
            FileName=Path.GetFullPath(tool),WorkingDirectory=root,Arguments=args,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true})){
            var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            if(p.ExitCode!=0)throw new Exception(args+" "+stderr.Result+" "+stdout.Result);
        }
    }
    static void Check(string ext) {
        var j=new Job{Meter=new Transfer()};
        string dir=Directory.CreateDirectory(Path.Combine(root,ext)).FullName;
        string file=Path.Combine(dir,"한글 데이터.txt");
        byte[] bytes=new byte[1024*1024+7];new Random(34).NextBytes(bytes);File.WriteAllBytes(file,bytes);
        string empty=Path.Combine(dir,"empty");
        File.WriteAllBytes(empty,new byte[0]);
        Directory.CreateDirectory(Path.Combine(dir,"빈 폴더"));
        string title=new String('가',38)+".txt";
        File.WriteAllText(Path.Combine(dir,title),"long");
        foreach(int n in new[]{1,5,9}){
            var raw=Path.Combine(root,"raw"+n+".bin."+ext);
            Archive.Create(new[]{file},raw,n,j);
            Assert(j.Meter.Read().Ratio==Transfer.Ratio(bytes.Length,new FileInfo(raw).Length,false),"stream ratio");
            var archive=Archive.Open(raw,j);
            Assert(archive.UsesRust && archive.Items.Count==1 && archive.Items[0].Size==bytes.Length,"raw size");
            string output=archive.Extract(Path.Combine(root,"out"),null,j);
            Assert(File.ReadAllBytes(Path.Combine(output,"raw"+n+".bin")).SequenceEqual(bytes),"raw data");
        }
        string zero=Path.Combine(root,"empty."+ext);
        Archive.Create(new[]{empty},zero,1,j);
        Assert(Archive.Open(zero,j).Items.Single().Size==0,"empty frame");
        string dest=Path.Combine(root,"bundle.tar."+ext);
        Archive.Create(new[]{dir},dest,1,j);
        var a=Archive.Open(dest,j);
        Assert(a.Items.Count==5 && Archive.Stem(dest)=="bundle","listing");
        a.Extract(null,null,j);
        var one=a.Extract(Path.Combine(root,"part"),new[]{a.Items.Single(e=>e.Name==title).Id},j);
        Assert(Directory.GetFiles(one,"*",SearchOption.AllDirectories).Length==1 &&
            File.ReadAllText(Path.Combine(one,ext,title))=="long","selection");
        var all=a.Extract(Path.Combine(root,"all"),null,j);
        Assert(Directory.Exists(Path.Combine(all,ext,"빈 폴더")) && File.ReadAllBytes(Path.Combine(all,ext,Path.GetFileName(file))).SequenceEqual(bytes),"tree");
        Assert(j.Meter.Read().Percent==100,"meter");
        var stop=new CancellationTokenSource();
        var cancelled=new Job{Token=stop.Token,Report=(pct,name)=>stop.Cancel()};
        try{a.Extract(Path.Combine(root,"abort"),null,cancelled);throw new Exception("no cancel");}catch(OperationCanceledException){}
        Assert(!Directory.Exists(Path.Combine(root,"abort")),"Cancelled output");
        var bad=Path.Combine(root,"broken."+ext);
        Reject(()=>Archive.Create(new[]{dir},bad,1,j));
        Reject(()=>Archive.Create(new[]{file},bad,1,new Job{Secret="test"}));
        Reject(()=>Archive.Create(new[]{file},bad,1,j,512));
        var data=File.ReadAllBytes(dest);
        File.WriteAllBytes(bad,data.Take(data.Length-2).ToArray());
        Reject(()=>Archive.Open(bad,j));
        data[data.Length-1]^=1;File.WriteAllBytes(bad,data);
        Reject(()=>Archive.Open(bad,j));
        var outside=Path.Combine(root,"external."+ext);
        if(ext=="zst"){
            Cli(@"vendor\7z.exe","t bundle.tar.zst");
            Cli(@"vendor\7z.exe","x bundle.tar.zst -overify-zst");
            Cli(@"vendor\7z.exe","t verify-zst\\bundle.tar");
            Console.WriteLine("7-Zip Zstandard and TAR test PASS");
        } else if(File.Exists(@"build\lzcli\lz4.exe")) {
            Cli(@"build\lzcli\lz4.exe","-d bundle.tar.lz4 unpacked.tar");
            Cli(@"vendor\7z.exe","t unpacked.tar");
            Cli(@"build\lzcli\lz4.exe","unpacked.tar external.tar.lz4");
            Assert(Archive.Open(Path.Combine(root,"external.tar.lz4"),j).Items.Count==5,"external LZ4");
            Console.WriteLine("LZ4 CLI decode, encode and 7-Zip TAR test PASS");
        }
        var plain=Path.Combine(root,"plain-"+ext+".tar");
        Archive.Create(new[]{file,empty},plain,1,j);
        Archive.Create(new[]{plain},outside,1,j);
        var foreign=Path.Combine(root,"other.tar."+ext);
        File.Move(outside,foreign);
        Assert(Archive.Open(foreign,j).Items.Count==2,"external TAR");
        Console.WriteLine(ext+" single, folder, long names, selection, integrity, cancellation and damage PASS");
    }
    static void Benchmark(){
        var input=Path.Combine(root,"events.txt");
        using(var file=new StreamWriter(input,false,new UTF8Encoding(false))){
            var random=new Random(1);
            for(int i=0;i<160000;i++)file.WriteLine("2026-12-{0:00} service=export user={1} action=save archive_id={2} bytes={3} status=ok",1+i%28,i%360,random.Next(10000),random.Next());
        }
        Console.WriteLine("Input {0} bytes",new FileInfo(input).Length);
        foreach(string fmt in new[]{"zip","zst","lz4","zst-max","lz4-max"}){
            var job=new Job();string ext=fmt.Split('-')[0];
            string path=input+"."+ext;
            double[] pack=new double[3],read=new double[3];
            for(int i=-1;i<3;i++){
                var watch=Stopwatch.StartNew();
                Archive.Create(new[]{input},path,fmt.EndsWith("-max")?9:fmt=="lz4"?1:5,job);
                if(i>=0)pack[i]=watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                var output=Archive.Open(path,job).Extract(Path.Combine(root,"unpack"),null,job);
                if(i>=0)read[i]=watch.Elapsed.TotalMilliseconds;
                if(i==2) {
                    Assert(File.ReadAllBytes(Path.Combine(output,"events.txt")).SequenceEqual(File.ReadAllBytes(input)),"verify");
                    Console.WriteLine("{0} bytes={1} pack={2:F1} ms open+unpack={3:F1} ms",fmt,new FileInfo(path).Length,pack.OrderBy(t=>t).ElementAt(1),read.OrderBy(t=>t).ElementAt(1));
                }
                Directory.Delete(output,true);File.Delete(path);
            }
        }
    }
    static int Main(string[] args){
        root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","streams-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            if(args.Contains("--bench"))Benchmark();
            else {Check("zst");Check("lz4");}
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{Directory.Delete(root,true);}
    }
}
