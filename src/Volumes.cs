using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace Moa {
    // A 7z.001 set is a single seekable byte stream split at fixed byte offsets.
    internal sealed class Volumes : Stream {
        readonly string prefix;
        readonly long partSize;
        readonly bool writing;
        long position,length;
        int part;
        FileStream current;
        internal readonly List<string> Files=new List<string>();
        internal readonly List<DateTime> Stamps=new List<DateTime>();
        internal static bool First(string path) {return path.EndsWith(".7z.001",StringComparison.OrdinalIgnoreCase);}
        string Name(int i) { return prefix+"."+i.ToString("D3",CultureInfo.InvariantCulture); }
        internal Volumes(string path,long size,CancellationToken token) {
            writing=size>0;
            prefix=writing?path:Path.ChangeExtension(path,null);
            if(writing) {partSize=size;return;}
            partSize=new FileInfo(path).Length;
            if(partSize==0) throw new InvalidDataException("첫 번째 조각이 비어 있습니다.");
            for(int i=1;File.Exists(Name(i));i++) {
                token.ThrowIfCancellationRequested();
                var file=new FileInfo(Name(i));
                Archive.NoLink(file.FullName);
                if(length%partSize!=0 || file.Length==0 || file.Length>partSize) throw new InvalidDataException("분할 파일 크기가 맞지 않습니다.");
                length=checked(length+file.Length);
                Files.Add(file.FullName); Stamps.Add(file.LastWriteTimeUtc);
            }
        }
        internal void Publish(string destination,CancellationToken token) {
            var moved=new List<string>();
            try {
                for(int i=Files.Count;i>0;i--) {
                    token.ThrowIfCancellationRequested();
                    string name=destination+"."+i.ToString("D3",CultureInfo.InvariantCulture);
                    File.Move(Files[i-1],name); moved.Add(name);
                }
            } catch { foreach(string p in moved) File.Delete(p); throw; }
        }
        void SelectPart() {
            int index=checked((int)(position/partSize)+1);
            if(part==index) return;
            if(current!=null) current.Dispose();
            if(writing && index>Files.Count) {
                if(index!=Files.Count+1) throw new IOException("분할 파일 위치 오류");
                current=new FileStream(Name(index),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                Files.Add(Name(index));
            } else {
                if(index>Files.Count) throw new EndOfStreamException();
                current=new FileStream(Files[index-1],FileMode.Open,writing?FileAccess.ReadWrite:FileAccess.Read,FileShare.Read);
            }
            part=index;
        }
        public override void Write(byte[] data,int offset,int count) {
            if(!writing) throw new NotSupportedException();
            while(count>0) {
                SelectPart();
                current.Position=position%partSize;
                int n=(int)Math.Min(count,partSize-current.Position);
                current.Write(data,offset,n);
                count-=n; offset+=n; position+=n; length=Math.Max(length,position);
            }
        }
        public override int Read(byte[] data,int offset,int count) {
            if(position>=length || count==0) return 0;
            SelectPart(); current.Position=position%partSize;
            int n=current.Read(data,offset,(int)Math.Min(count,partSize-current.Position));
            if(n==0) throw new EndOfStreamException();
            position+=n;return n;
        }
        public override long Seek(long offset,SeekOrigin origin) {
            long next=checked(offset+(origin==SeekOrigin.Begin?0:origin==SeekOrigin.Current?position:length));
            if(next<0) throw new IOException("잘못된 파일 위치입니다.");
            position=next;return next;
        }
        public override long Position {get{return position;}set{Seek(value,SeekOrigin.Begin);}}
        public override long Length {get{return length;}}
        public override bool CanRead {get{return true;}}
        public override bool CanSeek {get{return true;}}
        public override bool CanWrite {get{return writing;}}
        public override void SetLength(long value) {
            if(value!=length) throw new NotSupportedException();
        }
        public override void Flush(){if(current!=null)current.Flush();}
        protected override void Dispose(bool disposing){ if(disposing && current!=null)current.Dispose();base.Dispose(disposing);}
    }
}
