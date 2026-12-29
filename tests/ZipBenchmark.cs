using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using Moa;

class ZipBenchmark {
    public static double WorkerCpu;
    static long peak;
    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    static extern bool GetProcessMemoryInfo(IntPtr process, [System.Runtime.InteropServices.Out] long[] counters, int size);
    static readonly long[] memory=new long[9];
    public static void Sample(Process process) {
        if(GetProcessMemoryInfo(process.Handle,memory,72)) peak=Math.Max(peak,memory[1]);
    }
    static double Median(List<double> data){return data.OrderBy(x=>x).ElementAt(data.Count/2);}
    static void Run(string root, int count, int size) {
        string source = Directory.CreateDirectory(Path.Combine(root, "set"+count)).FullName;
        byte[] data = new byte[size];
        var random = new Random(2026);
        for(int i=0; i<count; i++) {
            for(int j=0; j<size; j++) data[j]=(byte)(j%128<20?random.Next(48,90):32+(j+i)%64);
            File.WriteAllBytes(Path.Combine(source,i+".txt"),data);
        }
        var times = new List<double>(); var reads=new List<double>();
        var job = new Job();
        Console.WriteLine(Machine.Read().Summary);
        if(Environment.GetEnvironmentVariable("MOA_BENCH_FAST")=="1")job.Settings.Mode=Speed.Fast;
        var packCpu=new List<double>();var unpackCpu=new List<double>();
        var packRam=new List<double>();var unpackRam=new List<double>();
        for(int i=0; i<6; i++) {
            string dest = Path.Combine(root, "test.zip");
            WorkerCpu=0;peak=0;var watch = Stopwatch.StartNew();
            Archive.Create(new[]{source},dest,5,job);
            watch.Stop();
            Console.Write("  {0}%/{1}",job.LastPlan.Load,job.LastPlan.Threads);
            if(i>0) times.Add(watch.Elapsed.TotalMilliseconds);
            if(i>0){packCpu.Add(WorkerCpu);packRam.Add(peak/1048576.0);}
            WorkerCpu=0;peak=0;watch.Restart();
            string output=Archive.Open(dest,job).Extract(Path.Combine(root,"output"+count),null,job);
            watch.Stop();
            Console.Write("->{0}%/{1}",job.LastPlan.Load,job.LastPlan.Threads);
            if(i==5)Console.WriteLine();
            if(i>0) reads.Add(watch.Elapsed.TotalMilliseconds);
            if(i>0){unpackCpu.Add(WorkerCpu);unpackRam.Add(peak/1048576.0);}
            if(i==5) {
                Console.WriteLine("Rust CPU ms pack {0:F1} unpack {1:F1} | sampled peak working set MiB pack {2:F1} unpack {3:F1}",Median(packCpu),Median(unpackCpu),Median(packRam),Median(unpackRam));
                Console.WriteLine("open + extract median {0:F1} ms",reads.OrderBy(t=>t).ElementAt(2));
                foreach(var file in Directory.EnumerateFiles(source)) {
                    var copy = Path.Combine(output,Path.GetFileName(source),Path.GetFileName(file));
                    if(!File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(copy))) throw new Exception(file);
                }
                Console.WriteLine("{0} files x {1} bytes | zip size {2} | median {3:F1} ms | {4} | verified",
                    count,size,new FileInfo(dest).Length,times.OrderBy(t=>t).ElementAt(2),
                    String.Join(" ",times.Select(t=>t.ToString("F1"))));
            }
            Directory.Delete(output,true);
            File.Delete(dest);
        }
    }
    static int Main() {
        string root = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","zip-bench-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Console.WriteLine(typeof(Archive).Assembly.FullName);
            Run(root,1000,4096);
            Run(root,48,1024*1024);
            Run(root,1,16*1024*1024);
            return 0;
        } catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{Directory.Delete(root,true);}
    }
}
