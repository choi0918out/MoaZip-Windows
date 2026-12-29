using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace Moa {
    internal sealed class ZipNames {
        internal static readonly int[] Pages={0,65001,949,932,936,950,1251,1252,874};
        internal static string Label(int page) {
            switch(page) {
                case 0: return "자동 감지";
                case 65001: return "UTF-8";
                case 949: return "한국어 (CP949)";
                case 932: return "일본어 (Shift-JIS)";
                case 936: return "중국어 간체 (GBK)";
                case 950: return "중국어 번체 (Big5)";
                case 1251: return "러시아어 (CP1251)";
                case 1252: return "서유럽 (CP1252)";
                case 874: return "태국어 (CP874)";
                default: throw new ArgumentException("지원하지 않는 코드페이지입니다.");
            }
        }
        internal readonly int Requested;
        internal int Effective,Detected;
        internal readonly Dictionary<int,string> Samples=new Dictionary<int,string>();
        internal ZipNames(int requested) {
            Label(requested);
            Effective=Requested=requested;
        }
        internal bool Fixed {get{return Detected!=0 && Samples.Count==0;}}
        internal string Title {get{
            if(Fixed)return "UTF-8 / ASCII";
            if(Requested!=0)return Label(Requested);
            return Detected==0?Label(0):"자동 · "+Label(Detected);
        }}
        internal void Receive(BinaryReader r) {
            Detected=r.ReadInt32();Effective=r.ReadInt32();
            Label(Detected);Label(Effective);
            int count=r.ReadByte();
            if(count!=0 && count!=Pages.Length-1)throw new InvalidDataException();
            var utf8=new UTF8Encoding(false,true);
            for(int i=0;i<count;i++){
                int cp=r.ReadInt32();Label(cp);
                int n=r.ReadInt32();
                if(n<0 || n>4*65535)throw new InvalidDataException();
                byte[] bytes=r.ReadBytes(n);
                if(bytes.Length!=n)throw new EndOfStreamException();
                string name=utf8.GetString(bytes);
                Samples.Add(cp,name.Length>180?name.Substring(0,179)+"…":name);
            }
        }
    }
}
