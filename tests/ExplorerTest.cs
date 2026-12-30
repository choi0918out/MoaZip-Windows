using Microsoft.Win32;
using Moa;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;

// Ask Windows to build a menu in memory using ONLY a disposable test key.
class ExplorerTest {
    [ComImport,Guid("000214E4-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu {
        [PreserveSig] int QueryContextMenu(IntPtr menu,uint index,uint first,uint last,uint flags);
    }
    [ComImport,Guid("000214F4-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2 {
        void Query();void Invoke();void GetCommandString();
        [PreserveSig] int HandleMenuMsg(uint msg,IntPtr wParam,IntPtr lParam);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Context {
        public IntPtr hwnd,callback,folder,psf;
        public uint count;
        public IntPtr items,association;
        public uint keys;
        public IntPtr handles;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void SHParseDisplayName(string path,IntPtr bc,out IntPtr item,uint mask,IntPtr attrs);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHBindToParent(IntPtr item,ref Guid iid,out IntPtr parent,out IntPtr child);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHCreateDefaultContextMenu(ref Context context,ref Guid iid,out IContextMenu menu);
    [DllImport("user32.dll")]static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")]static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetSubMenu(IntPtr h,int pos);
    [DllImport("user32.dll")]static extern int GetMenuItemCount(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetMenuString(IntPtr h,int pos,StringBuilder text,int size,uint flags);
    static IEnumerable<string> Labels(IntPtr menu,string prefix,IContextMenu2 dispatch) {
        for(int i=0;i<GetMenuItemCount(menu);i++) {
            var buf=new StringBuilder(512);
            GetMenuString(menu,i,buf,buf.Capacity,0x400);
            string name=prefix+buf.ToString().Replace("&","");
            if(buf.Length>0)yield return name;
            IntPtr child=GetSubMenu(menu,i);
            if(child!=IntPtr.Zero && name.StartsWith("모아집")) {
                if(dispatch!=null)dispatch.HandleMenuMsg(0x117,child,new IntPtr(i));
                foreach(string s in Labels(child,name+"/",dispatch))yield return s;
            }
        }
    }
    static string[] Read(RegistryKey key,string file) {
        IntPtr item,child;
        SHParseDisplayName(file,IntPtr.Zero,out item,0,IntPtr.Zero);
        var id=new Guid("000214E6-0000-0000-C000-000000000046");
        var context=new Context{count=1,keys=1,handles=Marshal.AllocHGlobal(IntPtr.Size),items=Marshal.AllocHGlobal(IntPtr.Size)};
        IntPtr handle=CreatePopupMenu();
        IContextMenu menu=null;
        try {
            SHBindToParent(item,ref id,out context.psf,out child);
            Marshal.WriteIntPtr(context.items,child);
            Marshal.WriteIntPtr(context.handles,key.Handle.DangerousGetHandle());
            id=typeof(IContextMenu).GUID;
            SHCreateDefaultContextMenu(ref context,ref id,out menu);
            Marshal.ThrowExceptionForHR(menu.QueryContextMenu(handle,0,1,0x6fff,0x10));
            var labels=Labels(handle,"",menu as IContextMenu2).ToArray();
            Console.WriteLine(Path.GetFileName(file)+"   "+String.Join(", ",labels));
            return labels;
        } finally {
            if(menu!=null)Marshal.ReleaseComObject(menu);
            DestroyMenu(handle);
            if(context.psf!=IntPtr.Zero)Marshal.Release(context.psf);
            Marshal.FreeCoTaskMem(item);Marshal.FreeHGlobal(context.items);Marshal.FreeHGlobal(context.handles);
            GC.KeepAlive(key);
        }
    }
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    static void CheckAssociations(RegistryKey key) {
        string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"테스트 프로그램.exe");
        var links=new Associations(key,exe);
        Check(links.Installed==null,"Opt in only");
        using(var ext=key.CreateSubKey(@"Software\Classes\.zip"))ext.SetValue("","Other.Handler");
        using(var other=key.CreateSubKey(@"Software\Classes\.zip\OpenWithProgids"))other.SetValue("Other.Prog","keep");
        bool launched=false;
        links.SetUpDefault(()=>launched=links.Here && links.SettingsUri=="ms-settings:defaultapps?registeredAppUser="+Uri.EscapeDataString("모아집"));
        Check(launched,"Direct default app settings");
        Check(links.Here,"Install path");
        using(var apps=key.OpenSubKey(@"Software\RegisteredApplications"))
        using(var table=key.OpenSubKey((string)apps.GetValue("모아집")+@"\FileAssociations")) {
            Check(table.ValueCount==18 && table.GetValue(".001")==null,"Extensions");
            foreach(string ext in Formats.Extensions) {
                string id=(string)table.GetValue("."+ext);
                using(var prog=key.OpenSubKey(@"Software\Classes\"+id))
                using(var icon=prog.OpenSubKey("DefaultIcon"))
                using(var cmd=prog.OpenSubKey(@"shell\open\command"))
                using(var choices=key.OpenSubKey(@"Software\Classes\."+ext+@"\OpenWithProgids")) {
                    Check((string)cmd.GetValue("")=="\""+exe+"\" --explorer open \"%1\"","Quoted open "+ext);
                    Check(choices.GetValue(id)!=null,"Candidate "+ext);
                    Check((string)icon.GetValue("")=="\""+Formats.IconPath(exe,ext)+"\",0","Icon path");
                    using(var stream=File.OpenRead(Formats.IconPath(exe,ext))) {
                        var dec=new System.Windows.Media.Imaging.IconBitmapDecoder(stream,System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                        Check(dec.Frames.Select(f=>f.PixelWidth).SequenceEqual(new[]{16,24,32,48,64,128,256}),"Icon frames");
                    }
                }
            }
        }
        var relocated=new Associations(key,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"다른 경로.exe"));
        relocated.Apply(true);
        Check(!links.Here && relocated.Here,"Relocate");
        relocated.Apply(false);
        using(var ext=key.OpenSubKey(@"Software\Classes\.zip"))
        using(var list=ext.OpenSubKey("OpenWithProgids")) {
            Check((string)ext.GetValue("")=="Other.Handler" && list.ValueCount==1 && (string)list.GetValue("Other.Prog")=="keep","Preserve other handlers");
        }
        Check(links.Installed==null && key.OpenSubKey(@"Software\Classes\MoaZip.Archive.zip")==null,"Remove");
        using(var conflict=key.CreateSubKey(@"Software\Classes\MoaZip.Archive.zip"))conflict.SetValue("","foreign");
        bool refused=false;
        try {links.Apply(true);}catch(IOException){refused=true;}
        Check(refused && links.Installed==null,"Foreign handler");
        Console.WriteLine("18 types, multi-size icons, relocation, unregistration and preservation PASS");
    }
    [STAThread] static int Main() {
        string tmp="MoaZipTest-"+Guid.NewGuid().ToString("N");
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build",tmp)).FullName;
        string sub=@"Software\"+tmp;
        bool created=false;
        try {
            using(var key=Registry.CurrentUser.CreateSubKey(sub)) {
                created=true;
                CheckAssociations(key);
                string exe=Path.Combine(root,"프로그램 폴더","MoaZip.exe");
                var menu=new ExplorerMenu(key,exe);
                var opts=menu.Read();
                Check(!opts.Enabled,"Initial");
                opts.Enabled=true;
                string zip=Path.Combine(root,"문서.ZIP"),txt=Path.Combine(root,"노트 & 1.txt"),split=Path.Combine(root,"분할.7z.001");
                foreach(var f in new[]{zip,txt,split})File.WriteAllText(f,"data");
                foreach(MenuLayout layout in Enum.GetValues(typeof(MenuLayout))) {
                    opts.Layout=layout;menu.Apply(opts);
                    var saved=menu.Read();
                    Check(saved.Enabled && saved.Layout==layout && saved.Selected.SetEquals(opts.Selected) && saved.Executable==exe,"Roundtrip");
                    using(var files=key.OpenSubKey(@"Software\Classes\*"))
                    using(var dirs=key.OpenSubKey(@"Software\Classes\Directory")) {
                        foreach(var f in new[]{zip,txt,split,root}) {
                            var labels=Read(f==root?dirs:files,f);
                            foreach(var a in ExplorerAction.All) {
                                string prefix=layout==MenuLayout.Group?"모아집/":layout==MenuLayout.Primary && !a.Primary?"모아집 더 보기/":"";
                                Check(labels.Contains(prefix+a.Title)==(a.ArchiveOnly==(f==zip || f==split)),"Unexpected menu: "+a.Id);
                            }
                        }
                    }
                }
                opts.Selected.Clear();opts.Selected.Add("zip");opts.Layout=MenuLayout.All;
                menu.Apply(opts);
                using(var zipKey=key.OpenSubKey(@"Software\Classes\*\shell\MoaZip.02.zip")) {
                    Check((string)zipKey.GetValue("MultiSelectModel")=="Single","Single selection");
                    using(var cmd=zipKey.OpenSubKey("command"))
                        Check((string)cmd.GetValue("")=="\""+exe+"\" --explorer zip \"%1\"","Quoting");
                }
                using(var test=key.CreateSubKey(@"Software\Classes\*\shell\MoaZip.other"))test.SetValue("untouched","true");
                opts.Enabled=false;menu.Apply(opts);
                Check(!menu.Read().Enabled,"Disabled");
                using(var other=key.OpenSubKey(@"Software\Classes\*\shell"))
                    Check(other.GetSubKeyNames().Single()=="MoaZip.other","Other keys");
                using(var foreign=key.CreateSubKey(@"Software\Classes\*\shell\MoaZip.02.zip"))foreign.SetValue("foreign",1);
                opts.Enabled=true;
                bool refused=false;
                try {menu.Apply(opts);}catch(IOException){refused=true;}
                Check(refused,"Owner check");
                Console.WriteLine("Shell filtering, layouts, custom selection, uninstall, owner and quoting PASS");
            }
            return 0;
        } catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally {
            if(created)Registry.CurrentUser.DeleteSubKeyTree(sub);
            Directory.Delete(root,true);
        }
    }
}
