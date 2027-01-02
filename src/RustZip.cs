using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Moa {
    // The worker never gets the final output name. Files are published only by Archive.
    internal static class RustZip {
        static readonly string Worker=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"moazip-core.exe");
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        internal static bool Available {get{return File.Exists(Worker);}}
        static void Put(BinaryWriter w,string value) {
            byte[] bytes=Utf8.GetBytes(value); w.Write(bytes.Length); w.Write(bytes);
        }
        static uint PackDate(DateTime time) {
            if(time.Year<1980 || time.Year>2107) return 0;
            return (uint)(((time.Year-1980)<<25)|(time.Month<<21)|(time.Day<<16)|
                (time.Hour<<11)|(time.Minute<<5)|(time.Second>>1));
        }
        static DateTime UnpackDate(uint time) {
            int v=(int)time;
            if(time==0) return default(DateTime);
            return new DateTime(1980+((v>>25)&127),(v>>21)&15,(v>>16)&31,(v>>11)&31,(v>>5)&63,(v&31)*2,DateTimeKind.Local);
        }
        internal static string Engine(int codec) {
            return codec==0?"Rust ZIP":(codec&3)==1?"Rust Zstandard":"Rust LZ4";
        }
        static Entry Next(BinaryReader r,uint id,int codec,long compressed) {
            int length=r.ReadInt32();
            if(length<=0 || length>131072) throw new InvalidDataException("잘못된 파일 이름입니다.");
            string relative=Archive.Validate(Utf8.GetString(r.ReadBytes(length)).Replace('/','\\'));
            var item=new Entry {Id=id,Relative=relative,Folder=r.ReadBoolean(),Size=r.ReadInt64()};
            if(codec==0) {
                item.Packed=r.ReadInt64();item.Modified=UnpackDate(r.ReadUInt32());item.Crc=r.ReadUInt32();
            } else {
                item.Packed=codec>=4?-1:compressed;
                long seconds=r.ReadInt64();
                if(seconds>0 && seconds<253402214400L)item.Modified=DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
            }
            if(item.Size<0 || (codec==0 && item.Packed<0)) throw new InvalidDataException("파일 크기가 올바르지 않습니다.");
            return item;
        }
        static void Stop(Process p) {
            try {if(!p.HasExited) p.Kill();} catch(InvalidOperationException){} catch(System.ComponentModel.Win32Exception){}
        }
        static bool Run(int mode,string path,List<Entry> items,Job job,Action<BinaryWriter> send,int codec,ZipNames names=null,Stream preview=null,Thumbnail thumbnail=null) {
            job.Token.ThrowIfCancellationRequested();
            bool image=mode==6 || mode==7 || mode==8;
            long total=codec!=0 && mode!=1?new FileInfo(path).Length:items.Sum(e=>e.Size);
            var seen=codec!=0 && mode==2?new HashSet<string>(StringComparer.OrdinalIgnoreCase):null;
            var info=new ProcessStartInfo {FileName=Worker,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardErrorEncoding=Utf8,UseShellExecute=false,CreateNoWindow=true};
            using(var p=Process.Start(info))
            using(job.Token.Register(()=>Stop(p))) {
                var err=p.StandardError.ReadToEndAsync();
                try {
                    using(var w=new BinaryWriter(new BufferedStream(p.StandardInput.BaseStream,65536),Utf8)) {
                        w.Write(0x36414f4d);w.Write(mode);Put(w,path);w.Write(codec);
                        if(codec!=0 && mode==2 && job.Meter!=null){
                            job.Meter.Begin(job.Route,1,0,Engine(codec),job.Settings.Mode);
                            job.Meter.Record(0,total,"목록을 읽고 있습니다.",0);
                        }
                        if(mode!=2 && !image){
                            var plan=job.Configure(codec==0?items.Count(e=>!e.Folder):1,mode>=3,items.Count,Engine(codec));
                            if(job.Meter!=null)job.Meter.Record(0,total,null,0);
                            w.Write(plan.Threads);w.Write(plan.MemoryMB);
                            bool sequential=job.Settings.Mode==Speed.Auto && job.Route.Kind==Medium.Hdd;
                            w.Write(sequential?512:128);
                        }
                        if(send!=null) send(w);
                    }
                    using(var r=new BinaryReader(new BufferedStream(p.StandardOutput.BaseStream,65536),Utf8)) {
                        while(true) {
                            job.Token.ThrowIfCancellationRequested();
                            int tag=r.ReadByte();
#if BENCHMARK
                            if(tag==2) ZipBenchmark.Sample(p);
#endif
                            if(tag==9 && (mode==7 || mode==8) && thumbnail!=null && thumbnail.Pixels==null) {
                                thumbnail.Read(r);
                            } else if(tag==8 && mode==4 && preview!=null) {
                                int count=r.ReadInt32();
                                if(count<=0 || count>524288 || count>items[0].Size-preview.Position)
                                    throw new InvalidDataException("미리보기 데이터의 크기가 올바르지 않습니다.");
                                byte[] bytes=r.ReadBytes(count);
                                if(bytes.Length!=count)throw new EndOfStreamException();
                                preview.Write(bytes,0,count);
                            } else if(tag==5 && mode==2 && names!=null) {
                                names.Receive(r);
                            } else if(tag==1 && mode==2) {
                                var item=Next(r,(uint)items.Count,codec,total);
                                if(seen!=null && !seen.Add(item.Relative))throw new InvalidDataException("중복된 파일 이름이 있습니다.");
                                items.Add(item);
                            } else if(tag==7 && mode==1) {
                                long input=r.ReadInt64(),output=r.ReadInt64();
                                if(input<0 || input>total || output<0)throw new InvalidDataException("압축 크기가 올바르지 않습니다.");
                                if(job.Meter!=null)job.Meter.Packed(input,output);
                            } else if(tag==6 && codec!=0 && mode!=1) {
                                long bytes=r.ReadInt64();
                                int completed=r.ReadInt32();
                                if(bytes<0 || bytes>total || completed<0 || completed>items.Count)throw new InvalidDataException("진행 정보가 올바르지 않습니다.");
                                string name=items.Count==0?"목록을 읽고 있습니다.":items[Math.Min(Math.Max(0,completed-1),items.Count-1)].Relative;
                                job.Record(bytes,total,name,completed);
                            } else if(tag==2 && mode!=2) {
                                int index=r.ReadInt32();long done=r.ReadInt64();
                                int completed=r.ReadInt32();
                                if(index<0 || index>=items.Count || done<0 || done>total || completed<0 || completed>items.Count) throw new InvalidDataException("진행 정보가 올바르지 않습니다.");
                                job.Record(done,total,items[index].Relative,completed);
                            } else if(tag==3 || (tag==4 && mode==2)) {
                                p.WaitForExit();
#if BENCHMARK
                                ZipBenchmark.WorkerCpu+=p.TotalProcessorTime.TotalMilliseconds;
#endif
                                job.Token.ThrowIfCancellationRequested();
                                if(p.ExitCode!=0) throw new EndOfStreamException();
                                if(!image && (mode!=2 || codec!=0) && job.Meter!=null)job.Meter.Finish();
                                return tag==3;
                            } else throw new InvalidDataException("압축 엔진의 버전을 확인해 주세요.");
                        }
                    }
                } catch(IOException) {
                    job.Token.ThrowIfCancellationRequested();
                    if(p.WaitForExit(500) && p.ExitCode!=0) {
                        string message=err.GetAwaiter().GetResult().Trim();
                        if(image)throw new InvalidDataException("이미지를 읽을 수 없습니다. 정상적인 JPG, PNG 또는 WebP 파일을 선택해 주세요.\n"+message);
                        throw new InvalidDataException(Engine(codec)+" 처리에 실패했습니다.\n"+message);
                    }
                    throw;
                } finally {
                    Stop(p);p.WaitForExit();Machine.Sample(true);
                }
            }
        }
        internal static void CheckImage(string path,Job job) {
            if(!Available)throw new IOException("이미지를 검사하려면 moazip-core.exe가 필요합니다.");
            Run(6,path,new List<Entry>(),job,null,0);
        }
        internal sealed class Thumbnail {
            internal int Width,Height;
            internal byte[] Pixels;
            internal void Read(BinaryReader reader) {
                Width=reader.ReadInt32();Height=reader.ReadInt32();
                if(Width<1 || Width>512 || Height<1 || Height>512)throw new InvalidDataException("미리보기 크기가 올바르지 않습니다.");
                int bytes=Width*Height*4;
                Pixels=reader.ReadBytes(bytes);
                if(Pixels.Length!=bytes)throw new EndOfStreamException();
            }
        }
        internal static Thumbnail PreviewImage(CoverSource image,Job job) {
            job.Token.ThrowIfCancellationRequested();
            if(!Available)throw new IOException("이미지를 표시하려면 moazip-core.exe가 필요합니다.");
            Archive.CheckParents(Path.GetDirectoryName(image.PathName));
            Archive.NoLink(image.PathName);
            var result=new Thumbnail();
            using(var file=File.OpenRead(image.PathName)) {
                image.Check(file);
                Run(7,image.PathName,new List<Entry>(),job,null,0,thumbnail:result);
            }
            if(result.Pixels==null)throw new InvalidDataException("이미지 미리보기를 받지 못했습니다.");
            return result;
        }
        internal static Thumbnail PreviewImage(string extension,byte[] data,Job job) {
            var result=new Thumbnail();
            Run(8,"preview"+extension,new List<Entry>(),job,w=>{w.Write(data.Length);w.Write(data);},0,thumbnail:result);
            if(result.Pixels==null)throw new InvalidDataException("이미지 미리보기를 받지 못했습니다.");
            return result;
        }
        internal static bool List(string zip,List<Entry> entries,Job job,ZipNames names,int codec=0) {
            return Run(2,zip,entries,job,w=>{if(codec==0)w.Write(names.Requested);},codec,names);
        }
        internal static void Create(string temp,List<Entry> entries,int level,Job job,int codec=0) {
            Run(1,temp,entries,job,w=>{
                w.Write(level);w.Write(entries.Count);
                foreach(var e in entries) {
                    job.Token.ThrowIfCancellationRequested();
                    Put(w,e.Source);Put(w,e.Relative.Replace('\\','/'));w.Write(e.Folder?1:0);
                    w.Write(e.Size);w.Write(PackDate(e.Modified));
                }
            },codec);
        }
        internal static void Extract(string file,string stage,List<Entry> items,Job job,int page,int codec=0,Stream preview=null,bool launch=false) {
            Run(launch?5:preview==null?3:4,file,items,job,w=>{
                if(codec==0)w.Write(page);Put(w,stage??"");w.Write(items.Count);
                foreach(var e in items) {
                    job.Token.ThrowIfCancellationRequested();
                    if(stage!=null) Archive.SafePath(stage,e.Relative);
                    w.Write(e.Id);Put(w,e.Relative.Replace('\\','/'));w.Write(e.Size);w.Write(e.Crc);w.Write(e.Folder?1:0);
                }
            },codec,null,preview);
            if(stage==null)return;
            string zone=launch?null:Archive.ReadZone(file);
            foreach(var e in items) {
                job.Token.ThrowIfCancellationRequested();
                if(e.Folder)continue;
                string output=Archive.SafePath(stage,e.Relative);
                if(new FileInfo(output).Length!=e.Size) throw new InvalidDataException("파일 크기가 일치하지 않습니다.");
                if(zone!=null)Archive.Mark(output,zone);
                if(e.Modified!=default(DateTime))File.SetLastWriteTime(output,e.Modified);
            }
        }
    }
}
