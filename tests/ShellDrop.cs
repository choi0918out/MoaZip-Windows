using System;
using System.Linq;
using System.IO.Compression;
using System.Text;
using Moa;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;

class ShellDrop {
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);
    [ComImport,Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IDropTarget target);
    }
    [ComImport,Guid("00000122-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropTarget {
        void DragEnter(System.Runtime.InteropServices.ComTypes.IDataObject data,int keys,long pt,ref int effect);
        void DragOver(int keys,long pt,ref int effect);
        void DragLeave();
        void Drop(System.Runtime.InteropServices.ComTypes.IDataObject data,int keys,long pt,ref int effect);
    }

    static void CopySelection(App app,DragFiles files,string destination) {
        var itemId=typeof(IShellItem).GUID;
        var targetId=typeof(IDropTarget).GUID;
        var handler=new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
        IShellItem folder;
        IDropTarget target;
        Directory.CreateDirectory(destination);
        SHCreateItemFromParsingName(destination,IntPtr.Zero,ref itemId,out folder);
        folder.BindToHandler(IntPtr.Zero,ref handler,ref targetId,out target);
        try {
            var data=files.Data;
            if(data.GetFileDropList().Cast<string>().Any(x=>File.Exists(x) || Directory.Exists(x)))throw new Exception("Eager drag extraction");
            int effect=1;
            target.DragEnter(data,1,0,ref effect);
            if(effect!=1)throw new Exception("Enter");
            effect=1;target.DragOver(1,0,ref effect);
            if(effect!=1)throw new Exception("Over");
            if(!app.PrepareDrop(files))throw new Exception("Prepare");
            effect=1;target.Drop(data,0,0,ref effect);
            if(effect!=1)throw new Exception("Drop");
        } finally {
            Marshal.ReleaseComObject(target);
            Marshal.ReleaseComObject(folder);
        }
    }
    [STAThread] static int Main() {
        try {
            new Application();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            Check();return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    static void Check() {
        var root=Directory.CreateDirectory(Path.GetFullPath("build/drop-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            var path=Path.Combine(root,"여행.zip");
            using(var zip=new ZipArchive(File.Create(path),ZipArchiveMode.Create,false,Encoding.UTF8)) {
                foreach(string name in new[]{"여행/지도.txt","여행/일정/첫날.txt","여행/일정/둘째날.txt","여행/빈 폴더/","다른 폴더/지도.txt","제외.txt"}) {
                    var entry=zip.CreateEntry(name);
                    if(!name.EndsWith("/"))using(var writer=new StreamWriter(entry.Open()))writer.Write(name);
                }
            }
            var app=new App(null,Path.Combine(root,"performance.txt"));
            var table=(System.Windows.Controls.DataGrid)app.Window.FindName("List");
            app.Open(path);
            var timeout=DateTime.UtcNow.AddSeconds(10);
            while(table.Items.Count!=3 && DateTime.UtcNow<timeout)app.Window.Dispatcher.Invoke(
                System.Windows.Threading.DispatcherPriority.Background,new Action(()=>System.Threading.Thread.Sleep(5)));
            if(table.Items.Count!=3)throw new Exception("Timed out opening test archive");
            app.OpenRow(table.Items.Cast<Entry>().Single(x=>x.Name=="여행"));
            var list=table.Items.Cast<Entry>().ToArray();
            ((System.Windows.Controls.Button)app.Window.FindName("ViewMode")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var entries=table.Items.Cast<Entry>().ToArray();
            var dest=Path.Combine(root,"dest");
            var temp=new string[0];
            using(var files=app.BeginDrop(list.Concat(new[]{entries.Single(x=>x.Name=="첫날.txt")}).ToArray())) {
                temp=files.Data.GetFileDropList().Cast<string>().ToArray();
                if(temp.Length!=3)throw new Exception("Ancestor deduplication");
                CopySelection(app,files,dest);
            }
            if(temp.Any(x=>File.Exists(x)||Directory.Exists(x)))throw new Exception("Cleanup");
            if(Directory.GetFileSystemEntries(dest).Length!=3 || !Directory.Exists(Path.Combine(dest,"빈 폴더")) ||
               File.ReadAllText(Path.Combine(dest,"지도.txt"))!="여행/지도.txt" ||
               File.ReadAllText(Path.Combine(dest,"일정","첫날.txt"))!="여행/일정/첫날.txt" ||
               File.ReadAllText(Path.Combine(dest,"일정","둘째날.txt"))!="여행/일정/둘째날.txt")throw new Exception("Dropped selection");
            var dup=entries.Where(x=>x.Name=="지도.txt").ToArray();
            using(var files=app.BeginDrop(dup))CopySelection(app,files,dest);
            if(dup.Any(x=>File.ReadAllText(Path.Combine(dest,x.Relative))!=x.Relative.Replace('\\','/')))throw new Exception("Name collision");
            using(var files=app.BeginDrop(list)) {
                try {
                    files.Prepare(new Job{Token=new System.Threading.CancellationToken(true)});
                    throw new Exception("No cancellation");
                } catch(OperationCanceledException) {}
                if(files.Data.GetFileDropList().Cast<string>().Any(x=>File.Exists(x)||Directory.Exists(x)))throw new Exception("Cancel cleanup");
            }
            if(!File.Exists(path) || entries.Length!=6)throw new Exception("Source archive");
            Console.WriteLine("Windows folder drop, nested selection, implicit and empty folders, name collision, cancellation and cleanup PASS");
        } finally {Directory.Delete(root,true);}
    }
}
