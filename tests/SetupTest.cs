using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Moa;

class SetupTest {
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegLoadAppKey(string file,out SafeRegistryHandle key,int access,int options,int reserved);
    static void Assert(bool ok) {if(!ok)throw new Exception("설치 검사 조건 불일치");}
    static void Reject(Action action) {
        try {action();}
        catch(IOException){return;}
        catch(InvalidDataException){return;}
        catch(OperationCanceledException){return;}
        throw new Exception("설치 검사에서 거부되지 않음");
    }
    static void CheckLink(string path,Setup setup) {
        var shortcut=(Setup.IShellLinkW)new Setup.ShellLink();
        try {
            ((IPersistFile)shortcut).Load(path,0);
            var target=new StringBuilder(32768);
            var folder=new StringBuilder(32768);
            shortcut.GetPath(target,target.Capacity,IntPtr.Zero,4);
            shortcut.GetWorkingDirectory(folder,folder.Capacity);
            Assert(String.Equals(target.ToString(),setup.Exe,StringComparison.OrdinalIgnoreCase));
            Assert(String.Equals(folder.ToString(),setup.App,StringComparison.OrdinalIgnoreCase));
        } finally {Marshal.FinalReleaseComObject(shortcut);}
    }
    static void Render(SetupWindow window,string name) {
        var panel=(FrameworkElement)window.Content;
        panel.Measure(new Size(512,Double.PositiveInfinity));
        panel.Arrange(new Rect(0,0,512,panel.DesiredSize.Height));
        panel.UpdateLayout();
        var bitmap=new RenderTargetBitmap(512,(int)Math.Ceiling(panel.DesiredSize.Height),96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()) {
            var bounds=new Rect(0,0,bitmap.PixelWidth,bitmap.PixelHeight);
            dc.DrawRectangle(Brushes.White,null,bounds);
            dc.DrawRectangle(new VisualBrush(panel),null,new Rect(30,26,panel.ActualWidth,panel.ActualHeight));
        }
        bitmap.Render(drawing);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using(var f=File.Create(Path.Combine("build",name+".png")))png.Save(f);
        window.Close();
    }
    static void Run(RegistryKey user,string root,Assembly package,string[] args) {
        string home=Path.Combine(root,"설치 Ω Ж"),menu=Path.Combine(root,"시작 Å"),desktop=Path.Combine(root,"바탕 화면 Ł");
        string start=Path.Combine(menu,"모아집.lnk"),link=Path.Combine(desktop,"모아집.lnk");
        var setup=new Setup(user,home,menu,desktop,root);
        var preview=new Setup(user,@"C:\Users\user\AppData\Local\Programs\MoaZip",menu,desktop,root);
        Render(new SetupWindow(preview,false),"setup-install");
        Render(new SetupWindow(preview,true),"setup-remove");
        Action install=()=>setup.Apply(package,false,true,CancellationToken.None);
        Action remove=()=>setup.Apply(null,true,false,CancellationToken.None);
        Reject(()=>setup.Apply(package,false,true,new CancellationToken(true)));
        Assert(!Directory.Exists(home) && !setup.Installed);
        Directory.CreateDirectory(home);
        string personal=Path.Combine(home,"보관.txt");
        File.WriteAllText(personal,"보관");
        Reject(install);Assert(File.ReadAllText(personal)=="보관");File.Delete(personal);
        byte[] image=File.ReadAllBytes(args[0]);
        byte[] zip=File.ReadAllBytes(args[1]);
        int offset=Enumerable.Range(0,image.Length-zip.Length+1).First(i=>image[i]==zip[0] && image[i+1]==zip[1] &&
            image[i+2]==zip[2] && image[i+3]==zip[3] && image.Skip(i).Take(32).SequenceEqual(zip.Take(32)));
        image[offset+zip.Length/2]^=1;
        var damaged=Assembly.Load(image);
        Reject(()=>setup.Apply(damaged,false,true,CancellationToken.None));
        Assert(!setup.Installed && !Directory.Exists(setup.App));
        Directory.CreateDirectory(desktop);
        File.WriteAllText(link,"기존");
        Reject(install);
        Assert(File.ReadAllText(link)=="기존" && !File.Exists(start) && !setup.Installed && !Directory.Exists(setup.App));
        setup.Apply(package,false,false,CancellationToken.None);
        Assert(setup.Installed && File.Exists(start) && !setup.Desktop && File.ReadAllText(link)=="기존");
        Reject(install);
        Assert(setup.Installed && File.Exists(setup.Exe) && File.ReadAllText(link)=="기존");
        File.Delete(link);
        System.Threading.Tasks.Task.Run(install).GetAwaiter().GetResult();
        Assert(setup.Desktop && File.Exists(link) && File.Exists(start));
        CheckLink(start,setup);
        CheckLink(link,setup);
        Console.WriteLine("유니코드 시작 메뉴·바탕 화면 바로가기의 대상과 작업 폴더 확인 통과");
        Assert(Directory.GetFiles(setup.App,"*",SearchOption.AllDirectories).Length==46);
        var hashes=new Dictionary<string,string>();
        UpdateFiles.Check(setup.App,Release.Current,true,null,hashes);
        using(var key=user.OpenSubKey(InstallRecord.Key)) {
            Assert((string)key.GetValue("AppHash")==InstallRecord.Digest(hashes));
            Assert((string)key.GetValue("DisplayVersion")==Release.Current.ToString(3));
        }
        if(args.Length>2) {
            byte[] bytes=File.ReadAllBytes(args[2]);
            var old=new Release{Number=Release.ParseTag("v2.12.0"),Size=bytes.Length,Digest=Release.Hash(new MemoryStream(bytes))};
            Assert(UpdateFiles.Clean(setup.App));
            Directory.CreateDirectory(setup.App);
            var previous=UpdateFiles.Unpack(bytes,setup.App,old);
            Assert(InstallRecord.Restart(user,home,old.Number,previous,()=>true));
            install();
            UpdateFiles.Check(setup.App,Release.Current,true,hashes);
            Console.WriteLine("이전 ZIP에서 설치형으로 업그레이드 통과");
        }
        Console.WriteLine("설치 취소·손상된 패키지·기존 폴더·바로가기 충돌과 복구·재설치 통과");
        var later=new Version(Release.Current.Major+1,0,0,0);
        Reject(()=>InstallRecord.Restart(user,home,later,new Dictionary<string,string>(),()=>{throw new IOException();}));
        install();
        Assert(InstallRecord.Restart(user,home,later,hashes,()=>true));
        using(var key=user.OpenSubKey(InstallRecord.Key))
            Assert((string)key.GetValue("DisplayVersion")==later.ToString(3));
        Reject(install);
        Assert(InstallRecord.Restart(user,home,Release.Current,hashes,()=>true));
        using(var f=File.OpenRead(setup.Exe)){Reject(install);Reject(remove);}
        string extra=Path.Combine(setup.App,"개인.txt");
        File.WriteAllText(extra,"보존");
        Reject(remove);Reject(install);Assert(File.ReadAllText(extra)=="보존");File.Delete(extra);
        string readme=Path.Combine(setup.App,"README.md");
        var original=File.ReadAllBytes(readme);
        File.WriteAllText(readme,"변경");
        Reject(remove);Reject(install);Assert(File.ReadAllText(readme)=="변경");File.WriteAllBytes(readme,original);
        using(var key=user.CreateSubKey(@"Software\MoaZip\Capabilities")) {
            key.SetValue("MoaZipPath",setup.Exe);Reject(remove);
            key.SetValue("MoaZipPath","다른 버전");
            File.WriteAllText(link,"다른 프로그램");
            File.WriteAllText(personal,"보존");
            remove();
            Assert((string)key.GetValue("MoaZipPath")=="다른 버전");
        }
        Assert(!setup.Installed && !Directory.Exists(setup.App) && !File.Exists(start));
        Assert(File.ReadAllText(link)=="다른 프로그램" && File.ReadAllText(personal)=="보존");
        Assert(Directory.GetFileSystemEntries(home).Length==1);
        Console.WriteLine("ZIP 업데이트 기록·하향 차단·잠금·개인 파일·다른 등록 보호·제거 통과");
    }
    [STAThread] static int Main(string[] args) {
        string root=UpdateFiles.Fresh(Path.GetFullPath("build"),"setup-test");
        try {
            var package=Assembly.Load(File.ReadAllBytes(args[0]));
            using(var payload=package.GetManifestResourceStream("MoaZip.zip"))
            using(var zip=File.OpenRead(args[1]))Assert(Release.Hash(payload)==Release.Hash(zip));
            SafeRegistryHandle handle;
            int error=RegLoadAppKey(Path.Combine(root,"test.hiv"),out handle,0x2001F,1,0);
            if(error!=0)throw new System.ComponentModel.Win32Exception(error);
            using(var user=RegistryKey.FromHandle(handle))Run(user,root,package,args);
            return 0;
        } catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally {Directory.Delete(root,true);}
    }
}
