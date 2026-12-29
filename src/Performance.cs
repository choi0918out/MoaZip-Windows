using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Moa {
    internal enum Speed { Auto, Eco, Balanced, Fast, Custom }
    internal sealed class Machine {
        [DllImport("kernel32.dll")] static extern bool GetLogicalProcessorInformationEx(int relation,byte[] buffer,ref int length);
        [DllImport("kernel32.dll")] static extern bool GetProcessAffinityMask(IntPtr process,out ulong mask,out ulong system);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory info);
        [StructLayout(LayoutKind.Sequential)]
        struct Memory {
            internal uint Length,Load;
            internal ulong Total,Free,TotalPage,FreePage,TotalVirtual,FreeVirtual,Extended;
        }
        internal int Logical=Math.Max(1,Environment.ProcessorCount),Cores,High,Low;
        internal int TotalMB,FreeMB,Load=-1;
        static long idle,total;
        static readonly object gate=new object();
        static int lastLoad=-1;
        // Exclude completed work from the next idle-time sample. Keep the last
        // measured load if two operations run back to back.
        internal static int Sample(bool reset=false) {
            lock(gate) {
                long i,k,u;
                if(!GetSystemTimes(out i,out k,out u))return -1;
                long elapsed=k+u-total;
                if(reset){idle=i;total=k+u;}
                else if(total==0 || elapsed>=2500000L*Environment.ProcessorCount) {
                    lastLoad=total==0?-1:(int)Math.Min(100,Math.Max(0,100-100.0*(i-idle)/elapsed));
                    idle=i;total=k+u;
                }
                return lastLoad;
            }
        }
        internal static Machine Read() {
            var m=new Machine{Load=Sample()};
            var ram=new Memory{Length=(uint)Marshal.SizeOf(typeof(Memory))};
            if(GlobalMemoryStatusEx(ref ram)){
                m.TotalMB=(int)(ram.Total>>20);m.FreeMB=(int)(ram.Free>>20);
            }
            ulong allowed,system;
            if(!GetProcessAffinityMask(new IntPtr(-1),out allowed,out system) || allowed==0)return m;
            int len=0;
            GetLogicalProcessorInformationEx(0,null,ref len);
            if(len<48 || len>1048576)return m;
            var data=new byte[len];
            if(!GetLogicalProcessorInformationEx(0,data,ref len))return m;
            int logical=0,cores=0,low=0,min=256,max=-1;
            // x64 RelationProcessorCore records. Do not infer topology across processor groups.
            for(int p=0;p<len;) {
                if(len-p<48)return m;
                int size=BitConverter.ToInt32(data,p+4);
                if(size<48 || size>len-p || BitConverter.ToUInt16(data,p+30)!=1 || BitConverter.ToUInt16(data,p+40)!=0)return m;
                ulong mask=BitConverter.ToUInt64(data,p+32)&allowed;
                if(mask!=0) {
                    cores++;
                    for(;mask!=0;mask&=mask-1)logical++;
                    int cls=data[p+9];
                    if(cls<min){min=cls;low=0;}
                    if(cls==min)low++;
                    max=Math.Max(max,cls);
                }
                p+=size;
            }
            if(logical>0){
                m.Logical=logical;m.Cores=cores;
                if(max>min){m.Low=low;m.High=cores-low;}
            }
            return m;
        }
        internal string Summary {
            get {
                string cores=Cores==0?"":Cores+"코어  ·  ";
                string mix=Low==0?"":"  (고성능 "+High+" / 효율 "+Low+")";
                string load=Load<0?"":"   ·   사용률 "+Load+"%";
                return "CPU   "+cores+Logical+"스레드"+mix+load+"\n메모리   "+
                    (TotalMB==0?"정보 없음":String.Format("{0:0.#} GB 중 {1:0.#} GB 사용 가능",TotalMB/1024.0,FreeMB/1024.0));
            }
        }
    }

    internal sealed class Plan {
        internal int Threads,MemoryMB,Load;
    }
    internal sealed class Performance {
        internal static readonly string[] Labels={"자동","절전","균형","최고 성능","사용자 지정"};
        internal Speed Mode;
        internal int Threads=Math.Min(64,Environment.ProcessorCount),MemoryMB=128;
        internal string Label {get{return Labels[(int)Mode];}}
        internal Plan Choose(Machine m,int files,bool unpack) {
            int n=Math.Max(1,Math.Min(64,m.Logical));
            int budget=m.TotalMB==0?32:Math.Max(8,Math.Min(512,m.FreeMB/8));
            int count=n;
            switch(Mode){
                case Speed.Eco: count=Math.Min(2,Math.Max(1,n/4));budget=Math.Min(32,budget);break;
                case Speed.Balanced: count=(n+1)/2;budget=Math.Min(96,budget);break;
                case Speed.Custom: count=Math.Min(n,Threads);budget=Math.Min(budget,MemoryMB);break;
                case Speed.Auto:
                    if(m.Load>=85)count=Math.Max(1,(n+3)/4);
                    else if(m.Load>=65)count=(n+1)/2;
                    else if(m.Load>=50)count=(3*n+3)/4;
                    else if(m.Low>0)count=Math.Max(1,n-m.Low/2);
                    if(unpack)count=Math.Min(count,Math.Max(4,m.Cores));
                    budget=Math.Min(256,budget);
                    break;
            }
            // A worker needs a codec, input and output buffers. Remaining budget feeds ZIP batches.
            count=Math.Min(Math.Min(count,files),budget/(unpack?1:2));
            return new Plan{Load=m.Load,Threads=Math.Max(1,count),MemoryMB=budget};
        }
        internal static string DefaultPath {
            get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MoaZip","performance.txt");}
        }
        internal static Performance Load(string path) {
            try {
                if(File.Exists(path) && new FileInfo(path).Length<100) {
                    string[] fields=File.ReadAllText(path).Trim().Split(',');
                    int mode,t,mb;
                    if(fields.Length==3 && int.TryParse(fields[0],out mode) && mode>=0 && mode<Labels.Length &&
                       int.TryParse(fields[1],out t) && t>=1 && t<=64 && int.TryParse(fields[2],out mb) && mb>=8 && mb<=512)
                        return new Performance{Mode=(Speed)mode,Threads=t,MemoryMB=mb};
                }
            } catch(IOException){}catch(UnauthorizedAccessException){}
            return new Performance();
        }
        internal void Save(string path) {
            WriteSetting(path,(int)Mode+","+Threads+","+MemoryMB);
        }
        internal static bool ReadDetails(string path) {
            try {return File.Exists(path) && new FileInfo(path).Length<10 && File.ReadAllText(path).Trim()=="1";}
            catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        internal static void WriteSetting(string path,string value) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N");
            try {
                File.WriteAllText(temp,value);
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
            } finally {if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
