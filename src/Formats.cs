using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moa {
    internal static class Formats {
        // .001 also belongs to unrelated split formats. Only handle .7z.001 inside the app.
        internal static readonly string[] Extensions={
            "zip","7z","rar","tar","zst","zstd","tzst","lz4","gz","tgz","bz2","xz","cab","iso","jar","zipx","apk","epub"
        };
        internal static readonly string[] Colors={
            "#007C70","#2862BA","#7A49B7","#AD571A","#0E789F","#0E789F","#0E789F","#AF3D6D",
            "#296A53","#296A53","#6651AD","#494E96","#4A697E","#4A628F","#995036","#007C70","#387035","#88477B"
        };
        internal static string IconPath(string exe,string ext) {
            return Path.Combine(Path.GetDirectoryName(exe),"icons",ext+".ico");
        }
        internal static string AssociationPath(string directory,string ext) {
            if(Array.IndexOf(Extensions,ext)<0)throw new ArgumentException("지원하지 않는 확장자입니다.");
            return Path.Combine(directory,"Associations","MoaZip-Default."+ext);
        }
        internal static bool IsAssociationFile(string path) {
            var file=new FileInfo(path);
            for(var folder=file.Directory;folder!=null;folder=folder.Parent)
                if((folder.Attributes & FileAttributes.ReparsePoint)!=0)return false;
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint)==0 && file.Length==0;
        }
        static readonly Dictionary<string,ImageSource> cache=new Dictionary<string,ImageSource>();
        internal static ImageSource Image(string file) {
            string ext=file.EndsWith(".7z.001",StringComparison.OrdinalIgnoreCase)?"7z":Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            if(Array.IndexOf(Extensions,ext)<0)return null;
            ImageSource icon;
            if(!cache.TryGetValue(ext,out icon)) {
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"icons",ext+".ico");
                if(!File.Exists(path))return null;
                using(var stream=File.OpenRead(path)) {
                    var decoder=new IconBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                    icon=decoder.Frames[2];
                    icon.Freeze();
                }
                cache.Add(ext,icon);
            }
            return icon;
        }
    }
}
