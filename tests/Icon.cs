using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Markup;
using System.IO;
using Moa;
using System.Globalization;
class Icon {
    [STAThread] static void Main(string[] outputs) {
        Window window;
        using(var f=File.OpenRead("src/Main.xaml")) window=(Window)XamlReader.Load(f);
        var logo=(Viewbox)((StackPanel)((Button)window.FindName("Home")).Content).Children[0];
        Save("src/Moa.ico",size=>{
            logo.Width=size;logo.Height=size;
            logo.Measure(new Size(size,size));logo.Arrange(new Rect(0,0,size,size));logo.UpdateLayout();
            return logo;
        });
        foreach(string output in outputs) {
            var directory=Directory.CreateDirectory(Path.Combine(output,"Associations"));
            if((directory.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new IOException("설정 폴더의 연결을 확인하세요. "+directory.FullName);
            foreach(string ext in Formats.Extensions) {
                string path=Formats.AssociationPath(output,ext);
                if(!File.Exists(path))File.Open(path,FileMode.CreateNew,FileAccess.Write).Dispose();
                if(!Formats.IsAssociationFile(path))throw new IOException("설정용 파일을 확인하세요. "+path);
            }
            if(directory.GetFileSystemInfos().Length!=Formats.Extensions.Length)
                throw new IOException("설정 폴더에 추가 항목이 있습니다. "+directory.FullName);
        }
        Directory.CreateDirectory("build/icons");
        for(int i=0;i<Formats.Extensions.Length;i++) {
            string ext=Formats.Extensions[i];
            Save("build/icons/"+ext+".ico",size=>Document(ext.ToUpperInvariant(),Formats.Colors[i],size));
        }
    }
    static Visual Document(string ext,string hex,int size) {
        var color=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        var visual=new DrawingVisual();
        using(var g=visual.RenderOpen()) {
            g.PushTransform(new ScaleTransform(size/64.0,size/64.0));
            g.DrawGeometry(Brushes.White,new Pen(color,2.5),Geometry.Parse("M9,7 Q9,3 13,3 H40 L55,18 V56 Q55,60 51,60 H13 Q9,60 9,56 Z"));
            g.DrawGeometry(color,null,Geometry.Parse("M39,3 L55,19 H43 Q39,19 39,15 Z"));
            for(int i=0;i<5;i++)
                g.DrawRectangle(color,null,new Rect(21+5*(i%2),4+5*i,6,4));
            g.DrawRoundedRectangle(color,null,new Rect(2,29,60,32),5,5);
            double fontSize=ext.Length<=2?25:ext.Length==3?22:18;
            var label=new FormattedText(ext,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),
                fontSize,Brushes.White,1);
            if(label.Width>56)label.SetFontSize(56*fontSize/label.Width);
            g.DrawText(label,new Point((64-label.Width)/2,44-label.Height/2));
            g.Pop();
        }
        return visual;
    }
    static void Save(string path,Func<int,Visual> render) {
        int[] sizes={16,24,32,48,64,128,256};
        using(var output=new BinaryWriter(File.Create(path))) {
            output.Write((ushort)0);output.Write((ushort)1);output.Write((ushort)sizes.Length);
            int offset=6+16*sizes.Length,entry=6;
            foreach(int size in sizes) {
                var image=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);image.Render(render(size));
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using(var mem=new MemoryStream()){
                    png.Save(mem);
                    output.BaseStream.Position=entry;
                    output.Write((byte)size);output.Write((byte)size);output.Write((ushort)0);
                    output.Write((ushort)1);output.Write((ushort)32);output.Write((int)mem.Length);output.Write(offset);
                    output.BaseStream.Position=offset;output.Write(mem.ToArray());
                    offset+=(int)mem.Length;entry+=16;
                }
            }
        }
    }
}
