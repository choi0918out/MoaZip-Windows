using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

// Run from hybrid. Each observation starts and closes only its own child process.
class Startup {
    delegate bool Callback(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback fn,IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder title,int max);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint message,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
    static IntPtr Find(int id,string expected) {
        IntPtr found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr data) {
            int pid;
            GetWindowThreadProcessId(h,out pid);
            if(pid!=id || !IsWindowVisible(h))return true;
            var title=new StringBuilder(512);
            GetWindowText(h,title,title.Capacity);
            if(expected==null?title.ToString()!="모아집":!title.ToString().Contains(expected))return true;
            found=h;
            return false;
        },IntPtr.Zero);
        return found;
    }
    static bool Check(IntPtr hwnd,int count,out SelectionItemPattern select) {
        select=null;
        var window=AutomationElement.FromHandle(hwnd);
        var target=window.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,count==0?"StartOpen":"List"));
        if(target==null || target.Current.IsOffscreen || !target.Current.IsEnabled)return false;
        if(count==0)return target.GetCurrentPattern(InvokePattern.Pattern)!=null;
        var grid=(GridPattern)target.GetCurrentPattern(GridPattern.Pattern);
        if(grid.Current.RowCount!=count)return false;
        var cell=grid.GetItem(0,0);
        if(cell==null || cell.Current.IsOffscreen || cell.Current.BoundingRectangle.IsEmpty)return false;
        var row=TreeWalker.ControlViewWalker.GetParent(cell);
        select=(SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern);
        return select!=null;
    }
    static void Measure(string version,string file,int count,int round) {
        string exe=Path.GetFullPath(@"dist\"+version+@"\MoaZip\MoaZip.exe");
        var info=new ProcessStartInfo(exe,file==null?"":"--explorer open \""+file+"\""){UseShellExecute=false};
        var clock=Stopwatch.StartNew();
        using(var child=Process.Start(info)) {
            IntPtr hwnd=IntPtr.Zero;
            try {
                while(clock.ElapsedMilliseconds<15000 && !child.HasExited) {
                    hwnd=Find(child.Id,Path.GetFileName(file));
                    IntPtr result;
                    if(hwnd!=IntPtr.Zero && child.WaitForInputIdle(0) &&
                        SendMessageTimeout(hwnd,0,IntPtr.Zero,IntPtr.Zero,2,2000,out result)!=IntPtr.Zero)break;
                    Thread.Sleep(1);
                }
                if(hwnd==IntPtr.Zero || child.HasExited || clock.ElapsedMilliseconds>=15000)throw new TimeoutException("Window");
                double ready=clock.Elapsed.TotalMilliseconds;
                SelectionItemPattern select;
                while(!Check(hwnd,count,out select)) {
                    if(clock.ElapsedMilliseconds>=15000 || child.HasExited)throw new TimeoutException("UI Automation");
                    Thread.Sleep(5);
                }
                double verified=clock.Elapsed.TotalMilliseconds;
                if(select!=null) {
                    select.Select();
                    if(!select.Current.IsSelected)throw new InvalidOperationException("First row selection failed.");
                }
                Console.WriteLine("{0},{1},{2},{3:F1},{4:F1}",round,version,count,ready,verified);
            } finally {
                if(!child.HasExited) {
                    // Windows may create an IME overlay before WPF creates its
                    // window. Close only the verified HWND, never a foreground window.
                    int pid;
                    IntPtr result;
                    GetWindowThreadProcessId(hwnd,out pid);
                    if(hwnd!=IntPtr.Zero && pid==child.Id)
                        SendMessageTimeout(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero,2,2000,out result);
                    if(!child.WaitForExit(2500))child.Kill();
                    child.WaitForExit();
                }
            }
        }
    }
    [MTAThread] static int Main(string[] args) {
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        string dir=Directory.CreateDirectory(Path.Combine("build","startup-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            int runs=args.Length==0?8:int.Parse(args[0]);
            var versions=args.Length<=1?new[]{"2.10.1","2.11"}:new[]{args[1]};
            Console.WriteLine("round,version,entries,window_ms,verified_ms");
            foreach(int count in new[]{0,100,5000}) {
                string file=null;
                if(count>0) {
                    file=Path.Combine(dir,"startup-"+count+".zip");
                    using(var archive=new ZipArchive(File.Create(file),ZipArchiveMode.Create)) {
                        var data=new byte[1024];
                        var random=new Random(211);
                        for(int i=0;i<count;i++) {
                            random.NextBytes(data);
                            using(var entry=archive.CreateEntry("sample-"+i.ToString("D5")+".txt").Open())entry.Write(data,0,data.Length);
                        }
                    }
                }
                for(int n=0;n<=runs;n++) {
                    foreach(string version in versions)Measure(version,file,count,n);
                    Array.Reverse(versions);
                }
                if(file!=null)File.Delete(file);
            }
            return 0;
        } catch(Exception error) { Console.Error.WriteLine(error);return 1; }
        finally {if(Directory.GetFiles(dir).Length==0)Directory.Delete(dir);}
    }
}
