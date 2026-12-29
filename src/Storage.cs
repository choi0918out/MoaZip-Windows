using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Moa {
    internal enum Medium { Unknown, Network, Hdd, Ssd, Nvme }

    // Query metadata only. Scope the cache to one operation so a reconnected
    // removable device never inherits the previous device's policy.
    internal sealed class Storage {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetVolumePathName(string path,StringBuilder volume,int size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder name,int size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern uint GetDriveType(string root);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string path,uint access,int share,IntPtr attrs,int mode,int flags,IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool DeviceIoControl(SafeFileHandle h,uint code,byte[] input,int length,
            [Out] byte[] output,int capacity,out int received,IntPtr overlapped);

        static byte[] Query(SafeFileHandle handle,byte property,int minimum) {
            var request=new byte[12];request[0]=property;
            var result=new byte[1024];
            int length;
            if(!DeviceIoControl(handle,0x2D1400,request,request.Length,result,result.Length,out length,IntPtr.Zero)
                || length<minimum || BitConverter.ToUInt32(result,4)<minimum)return null;
            return result;
        }
        internal static Medium Classify(int bus,int seek) {
            if(bus==17)return Medium.Nvme;
            if(bus==14 || bus==15 || bus==16 || bus==8 || bus==9)return Medium.Unknown;
            if(seek==1)return Medium.Hdd;
            if(seek==0 && (bus==1 || bus==3 || bus==10 || bus==11))return Medium.Ssd;
            return Medium.Unknown;
        }
        static Medium Device(SafeFileHandle handle) {
            var descriptor=Query(handle,0,32);
            int bus=descriptor==null?-1:BitConverter.ToInt32(descriptor,28);
            var penalty=Query(handle,7,9);
            return Classify(bus,penalty==null?-1:penalty[8]);
        }
        static Medium Probe(string mount) {
            uint type=GetDriveType(mount);
            if(type==4)return Medium.Network;
            if(type!=3 && type!=2)return Medium.Unknown;
            var name=new StringBuilder(128);
            if(!GetVolumeNameForVolumeMountPoint(mount,name,name.Capacity))return Medium.Unknown;
            using(var h=CreateFile(name.ToString().TrimEnd('\\'),0,7,IntPtr.Zero,3,0,IntPtr.Zero)) {
                if(h.IsInvalid)return Medium.Unknown;
                var direct=Device(h);
                if(direct!=Medium.Unknown)return direct;
                // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, x64 DISK_EXTENT alignment.
                // Multiple extents can represent mixed storage. Do not guess.
                var extents=new byte[256];int length;
                if(!DeviceIoControl(h,0x560000,null,0,extents,extents.Length,out length,IntPtr.Zero)
                    || length<32 || BitConverter.ToUInt32(extents,0)!=1)return Medium.Unknown;
                string disk=@"\\.\PhysicalDrive"+BitConverter.ToUInt32(extents,8);
                using(var physical=CreateFile(disk,0,7,IntPtr.Zero,3,0,IntPtr.Zero))
                    return physical.IsInvalid?Medium.Unknown:Device(physical);
            }
        }
        readonly Dictionary<string,Medium> mounts=new Dictionary<string,Medium>(StringComparer.OrdinalIgnoreCase);
        internal Medium Detect(string directory) {
            if(String.IsNullOrEmpty(directory))return Medium.Unknown;
            if(directory.StartsWith(@"\\",StringComparison.Ordinal) || GetDriveType(Path.GetPathRoot(directory))==4)return Medium.Network;
            var name=new StringBuilder(1024);
            if(!GetVolumePathName(directory,name,name.Capacity))return Medium.Unknown;
            string root=name.ToString();
            Medium kind;
            if(!mounts.TryGetValue(root,out kind))mounts[root]=kind=Probe(root);
            return kind;
        }
        internal static string Label(Medium m) {
            switch(m) {
                case Medium.Hdd:return "HDD";
                case Medium.Ssd:return "SSD";
                case Medium.Nvme:return "NVMe SSD";
                case Medium.Network:return "네트워크";
                default:return "종류 미확인";
            }
        }
        internal static string Location(string directory,Medium kind) {
            string root=Path.GetPathRoot(directory).TrimEnd('\\');
            if(root.StartsWith(@"\\",StringComparison.Ordinal))return "네트워크";
            return kind==Medium.Unknown?root:root+" ("+Label(kind)+")";
        }
        internal static string Describe(string[] from,string to) {
            string source=String.Join(", ",from);
            if(String.IsNullOrEmpty(to) || source==to)return source;
            return source+"  →  "+to;
        }
        internal static Storage Route(IEnumerable<string> sources,string output) {
            var storage=new Storage();
            var kinds=new HashSet<Medium>();
            var places=new List<string>();
            foreach(var dir in sources.Select(p=>Path.GetDirectoryName(p)).Distinct(StringComparer.OrdinalIgnoreCase)){
                var kind=storage.Detect(dir);
                kinds.Add(kind);
                var place=Location(dir,kind);
                if(!places.Contains(place))places.Add(place);
            }
            string target=null;
            if(output!=null) {
                string dir=Path.GetDirectoryName(output);
                var kind=storage.Detect(dir);
                kinds.Add(kind);
                target=Location(dir,kind);
            }
            storage.Summary=Describe(places.ToArray(),target);
            storage.Kind=Limit(kinds);
            return storage;
        }
        internal static Medium Limit(IEnumerable<Medium> kinds) {
            if(kinds.Contains(Medium.Hdd))return Medium.Hdd;
            if(kinds.Contains(Medium.Network))return Medium.Network;
            if(kinds.Contains(Medium.Unknown))return Medium.Unknown;
            return kinds.Contains(Medium.Ssd)?Medium.Ssd:Medium.Nvme;
        }
        internal Medium Kind;
        internal string Summary;
        internal void Adjust(Plan plan,Speed mode,bool unpack) {
            if(mode!=Speed.Auto)return;
            int cap;
            switch(Kind){
                case Medium.Hdd:cap=1;break;
                case Medium.Network:cap=2;break;
                case Medium.Ssd:cap=unpack?6:8;break;
                case Medium.Nvme:cap=unpack?16:24;break;
                default:return;
            }
            plan.Threads=Math.Min(plan.Threads,cap);
        }
    }
}
