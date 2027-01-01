using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Moa {
    // x64 7-Zip ABI. Method order follows IArchive.h, IStream.h and IPassword.h.
    [StructLayout(LayoutKind.Explicit, Size=24)]
    public struct Prop {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Value;
        public static Prop Text(string s) { return new Prop { Type=8, Value=Marshal.StringToBSTR(s).ToInt64() }; }
        public static Prop Bool(bool b) { return new Prop { Type=11, Value=b ? -1 : 0 }; }
        public static Prop Number(int x) { return new Prop { Type=19, Value=x }; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref Prop v);
        public void Clear() { PropVariantClear(ref this); }
        public object Take() {
            try {
                switch(Type) {
                    case 8: return Marshal.PtrToStringBSTR(new IntPtr(Value));
                    case 11: return (short)Value!=0;
                    case 17: return (long)(byte)Value;
                    case 18: return (long)(ushort)Value;
                    case 19: return (long)(uint)Value;
                    case 21: return Value;
                    case 64: return Value>0 && Value<=DateTime.MaxValue.ToFileTimeUtc() ? (object)DateTime.FromFileTimeUtc(Value).ToLocalTime() : null;
                    default: return null;
                }
            } finally { Clear(); }
        }
    }
    [ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IReader {
        [PreserveSig] int Open(IInput stream, IntPtr limit, IOpening callback);
        [PreserveSig] int Close();
        void Count(out uint num);
        void Property(uint index, uint id, out Prop value);
        [PreserveSig] int Extract([In,MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] uint[] indices, uint count, int test, IExtract callback);
        void ArchiveProperty(uint id, out Prop value);
    }
    [ComImport, Guid("23170F69-40C1-278A-0000-000600A00000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWriter {
        [PreserveSig] int Update(IWrite stream, uint count, IUpdate callback);
    }
    [ComImport, Guid("23170F69-40C1-278A-0000-000600030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOptions {
        void Set([In,MarshalAs(UnmanagedType.LPArray, ArraySubType=UnmanagedType.LPWStr,SizeParamIndex=2)] string[] names,
            [In,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] Prop[] values, uint count);
    }
    [Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInput {
        void Read(IntPtr buffer, uint size, IntPtr read);
        void Seek(long offset, uint origin, IntPtr position);
    }
    [Guid("23170F69-40C1-278A-0000-000300010000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IRead { void Read(IntPtr buffer, uint size, IntPtr read); }
    [Guid("23170F69-40C1-278A-0000-000300020000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWrite { void Write(IntPtr buffer, uint size, IntPtr written); }
    [Guid("23170F69-40C1-278A-0000-000300040000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOutput {
        void Write(IntPtr buffer, uint size, IntPtr written);
        void Seek(long offset, uint origin, IntPtr position);
        void SetSize(long size);
    }
    [Guid("23170F69-40C1-278A-0000-000500100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPassword { void Password([MarshalAs(UnmanagedType.BStr)] out string password); }
    [Guid("23170F69-40C1-278A-0000-000500110000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPassword2 { void Password2(out int defined,[MarshalAs(UnmanagedType.BStr)] out string password); }
    [Guid("23170F69-40C1-278A-0000-000600100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOpening {
        void SetTotal(IntPtr files, IntPtr bytes);
        void SetCompleted(IntPtr files, IntPtr bytes);
    }
    [Guid("23170F69-40C1-278A-0000-000600200000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExtract {
        void SetTotal(long total);
        void SetCompleted(IntPtr completed);
        void GetStream(uint index, out IWrite stream, int mode);
        void PrepareOperation(int mode);
        void SetOperationResult(int result);
    }
    [Guid("23170F69-40C1-278A-0000-000600800000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUpdate {
        void SetTotal(long total);
        void SetCompleted(IntPtr completed);
        void GetUpdateItemInfo(uint index, IntPtr data, IntPtr props, IntPtr originalIndex);
        void GetProperty(uint index, uint id, out Prop value);
        void GetStream(uint index, out IRead stream);
        void SetOperationResult(int result);
    }
    internal static class Native {
        [DllImport("7z.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        static extern int CreateObject(ref Guid clsid, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        internal static T New<T>(int code) {
            Guid cls = new Guid("23170F69-40C1-278A-1000-000110"+code.ToString("X2")+"0000");
            Guid iid = typeof(T).GUID;
            object obj;
            Marshal.ThrowExceptionForHR(CreateObject(ref cls,ref iid,out obj));
            return (T)obj;
        }
    }

    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Sequential : IRead { 
        readonly Input input;
        internal Sequential(Input stream) { input=stream; }
        public void Read(IntPtr buffer,uint size,IntPtr read){ input.Read(buffer,size,read); }
    }
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Input : IInput, IDisposable {
        readonly Stream data;
        readonly CancellationToken token;
        readonly bool closeAtEnd;
        internal long Start;
        byte[] buf;
        bool eof;
        internal Action<int> OnRead {get;set;}
        public Input(Stream s,CancellationToken ct,bool auto=false) { data=s; token=ct; closeAtEnd=auto; }
        public void Read(IntPtr buffer,uint size,IntPtr read) {
            token.ThrowIfCancellationRequested();
            int n=0;
            if (!eof && size>0) {
                int want=(int)Math.Min(size,131072);
                if(closeAtEnd) want=(int)Math.Min(want,data.Length);
                if (buf==null || buf.Length<want) buf=new byte[want];
                n=data.Read(buf,0,want);
                if(n>0) Marshal.Copy(buf,0,buffer,n);
                if(OnRead!=null)OnRead(n);
                if(closeAtEnd && data.Position==data.Length) Dispose();
            }
            if(read!=IntPtr.Zero) Marshal.WriteInt32(read,n);
        }
        public void Seek(long offset,uint origin,IntPtr position) {
            // Expose the ZIP as a separate stream, excluding the image from header detection.
            if(Start!=0) {
                offset=checked(offset+(origin==0?Start:origin==1?data.Position:data.Length));
                if(offset<Start)throw new IOException("잘못된 압축 파일 위치입니다.");
                origin=0;
            }
            long result=data.Seek(offset,(SeekOrigin)origin)-Start;
            if(position!=IntPtr.Zero) Marshal.WriteInt64(position,result);
        }
        public void Dispose() { eof=true; data.Dispose(); buf=null; }
    }
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Output : IWrite, IOutput, IDisposable {
        readonly Stream data;
        readonly CancellationToken token;
        readonly long limit;
        internal long Start;
        internal Action<long> OnPosition {get;set;}
        internal long Length {get{return data.Length;}}
        readonly byte[] buf;
        public Output(Stream s,CancellationToken ct,long max=long.MaxValue) { data=s; token=ct; limit=max; buf=new byte[(int)Math.Max(1,Math.Min(65536,max))]; }
        public void Write(IntPtr buffer,uint size,IntPtr written) {
            token.ThrowIfCancellationRequested();
            if(size>limit-data.Position) throw new InvalidDataException("예상 크기를 초과했습니다.");
            for (int pos=0;pos<size;) {
                int n=(int)Math.Min(buf.Length,size-pos);
                Marshal.Copy(IntPtr.Add(buffer,pos),buf,0,n);
                data.Write(buf,0,n); pos+=n;
            }
            if(OnPosition!=null)OnPosition(data.Position);
            if(written!=IntPtr.Zero) Marshal.WriteInt32(written,(int)size);
        }
        public void Seek(long offset,uint origin,IntPtr position) {
            if(Start!=0) {
                offset=checked(offset+(origin==0?Start:origin==1?data.Position:data.Length));
                if(offset<Start)throw new IOException("잘못된 압축 파일 위치입니다.");
                origin=0;
            }
            long result=data.Seek(offset,(SeekOrigin)origin)-Start;
            if(result>limit) throw new InvalidDataException();
            if(position!=IntPtr.Zero) Marshal.WriteInt64(position,result);
        }
        public void SetSize(long size) {
            if(size<0 || size>limit) throw new InvalidDataException();
            data.SetLength(checked(Start+size));
        }
        public void Dispose() { data.Dispose(); }
    }
}


