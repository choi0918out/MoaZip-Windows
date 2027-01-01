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
            SHParseDisplayName(Path.GetDirectoryName(file),IntPtr.Zero,out context.folder,0,IntPtr.Zero);
            SHBindToParent(item,ref id,out context.psf,out child);
            Marshal.WriteIntPtr(context.items,child);
            Marshal.WriteIntPtr(context.handles,key.Handle.DangerousGetHandle());
            id=typeof(IContextMenu).GUID;
            SHCreateDefaultContextMenu(ref context,ref id,out menu);
            Marshal.ThrowExceptionForHR(menu.QueryContextMenu(handle,0,1,0x6fff,0x1090));
            var labels=Labels(handle,"",menu as IContextMenu2).ToArray();
            Console.WriteLine(Path.GetFileName(file)+"   "+String.Join(", ",labels));
            return labels;
        } finally {
            if(menu!=null)Marshal.ReleaseComObject(menu);
            DestroyMenu(handle);
            if(context.psf!=IntPtr.Zero)Marshal.Release(context.psf);
            Marshal.FreeCoTaskMem(context.folder);Marshal.FreeCoTaskMem(item);Marshal.FreeHGlobal(context.items);Marshal.FreeHGlobal(context.handles);
            GC.KeepAlive(key);
        }
    }
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    [ComImport,Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICommand {
        void GetTitle(IntPtr items,[MarshalAs(UnmanagedType.LPWStr)]out string name);
        void GetIcon();void GetToolTip();void GetCanonicalName();
        void GetState(IntPtr items,int slow,out uint state);
    }
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHCreateShellItemArrayFromIDLists(uint count,IntPtr[] ids,out IntPtr items);
    // The test manifest activates the adjacent DLL without installing it in Explorer.
    static void CheckTitle(string path,string stem) {
        IntPtr item,items=IntPtr.Zero;
        SHParseDisplayName(path,IntPtr.Zero,out item,0,IntPtr.Zero);
        try {
            SHCreateShellItemArrayFromIDLists(1,new[]{item},out items);
            foreach(var pair in ExplorerMenu.Handlers.Where(x=>!x.Key.StartsWith("each"))) {
                var handler=(ICommand)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(pair.Value)));
                try {
                    string title;
                    handler.GetTitle(items,out title);
                    string expected="‘"+stem.Replace("&","&&")+(pair.Key=="zip"?".zip’으로 압축":".7z’로 압축");
                    Check(title==expected,"Title: "+title+" vs "+expected);
                    uint state;
                    handler.GetState(IntPtr.Zero,0,out state);
                    Check(state==2,"Missing selection must be hidden");
                    handler.GetState(items,0,out state);
                    Check(state==0,"Single selection must be enabled");
                } finally {Marshal.ReleaseComObject(handler);}
            }
        } finally {
            if(items!=IntPtr.Zero)Marshal.Release(items);
            Marshal.FreeCoTaskMem(item);
        }
    }
    static void CheckMultiple(params string[] files) {
        var ids=new IntPtr[files.Length];
        IntPtr items=IntPtr.Zero;
        try {
            for(int i=0;i<ids.Length;i++)SHParseDisplayName(files[i],IntPtr.Zero,out ids[i],0,IntPtr.Zero);
            SHCreateShellItemArrayFromIDLists((uint)ids.Length,ids,out items);
            foreach(var action in ExplorerAction.All.Where(a=>a.Multiple)) {
                var handler=(ICommand)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(ExplorerMenu.Handlers[action.Id])));
                try {
                    string title;uint state;
                    handler.GetTitle(items,out title);
                    Check(title==action.Title,"Multi title");
                    handler.GetState(IntPtr.Zero,0,out state);
                    Check(state==2,"Hide multi commands without a selection");
                    handler.GetState(items,0,out state);
                    bool visible=ids.Length>1 && action.ArchiveOnly==files.All(Archive.Known);
                    Check(state==(visible?0:2),"Multi selection visibility "+action.Id+" "+files[0]);
                } finally {Marshal.ReleaseComObject(handler);}
            }
        } finally {
            if(items!=IntPtr.Zero)Marshal.Release(items);
            foreach(IntPtr id in ids)Marshal.FreeCoTaskMem(id);
        }
    }
    static void CheckNavigation() {
        Check(DefaultNavigation.FileLink("SettingsPageAppsDefaultsFileExtensionView_HyperlinkButton","") &&
            DefaultNavigation.FileLink("","파일 형식별 기본 앱 선택") &&
            !DefaultNavigation.FileLink("SettingsPageAppsDefaultsProtocolView","프로토콜별 기본 앱 선택"),"Settings link");
        foreach(string ext in Formats.Extensions)
            Check(DefaultNavigation.Target(ext,"."+ext.ToUpperInvariant(),"item_ExtensionTextBlock"),"Exact label "+ext);
        foreach(string label in new[]{"zip",".zipx",".zip.001"," .zip",".zip 파일",".7z"})
            Check(!DefaultNavigation.Target("zip",label,"ExtensionTextBlock"),"Reject "+label);
        Check(!DefaultNavigation.Target("zip",".zip","ExtensionDescriptionTextBlock") &&
            !DefaultNavigation.Target("001",".001","ExtensionTextBlock"),"Ignore descriptions and unsupported types");
        const string picker="item_currentDefaultButton";
        Check(DefaultNavigation.Picker(picker,1,1,true,true) && !DefaultNavigation.Picker("ChangeDefaultButton",1,1,true,true)
            && !DefaultNavigation.Picker(picker,2,1,true,true) && !DefaultNavigation.Picker(picker,1,2,true,true)
            && !DefaultNavigation.Picker(picker,1,1,false,true) && !DefaultNavigation.Picker(picker,1,1,true,false),"One visible picker");
        IntPtr window=new IntPtr(1);
        Check(DefaultNavigation.Active(window,window,1,1,500) && !DefaultNavigation.Active(window,new IntPtr(2),1,1,500)
            && !DefaultNavigation.Active(window,window,1,2,500) && !DefaultNavigation.Active(window,window,1,1,9000)
            && !DefaultNavigation.Active(IntPtr.Zero,IntPtr.Zero,1,1,500),"Lost focus, superseded, timed out");
        double low=0,high=100;
        Check(DefaultNavigation.Next("zip",".001",".7z",0,ref low,ref high)==100 &&
            DefaultNavigation.Next("zip",".zoo",".zz",100,ref low,ref high)==50 &&
            DefaultNavigation.Next("zip",".m",".n",50,ref low,ref high)==75 &&
            DefaultNavigation.Next("zip",".z",".zzz",75,ref low,ref high)<0,"Bounded list search");
        Console.WriteLine("Windows 10 target, picker, foreground and scroll guards PASS");
    }
    static void CheckAssociations(RegistryKey key,string root) {
        string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"테스트 프로그램.exe");
        var links=new Associations(key,exe);
        Check(links.Installed==null,"Opt in only");
        using(var ext=key.CreateSubKey(@"Software\Classes\.zip"))ext.SetValue("","Other.Handler");
        using(var other=key.CreateSubKey(@"Software\Classes\.zip\OpenWithProgids"))other.SetValue("Other.Prog","keep");
        bool blocked=false;
        try {new Associations(Registry.CurrentUser,exe);}catch(InvalidOperationException){blocked=true;}
        Check(blocked,"Test process cannot register real associations");
        blocked=false;
        try {new ExplorerMenu(Registry.CurrentUser,exe);}catch(InvalidOperationException){blocked=true;}
        Check(blocked,"Test process cannot register real context menus");
        Check(Associations.SettingsUri(true)=="ms-settings:defaultapps?registeredAppUser="+Uri.EscapeDataString("모아집") &&
            Associations.SettingsUri(false)=="ms-settings:defaultapps","Windows settings URIs");
        Check(Associations.Guide("rar",false).Contains("연결 프로그램 → 변경 → 모아집 → 확인"),"Properties instructions");
        string launched=null,shown=null;
        Associations.TestLaunch=uri=>launched=uri;
        Associations.TestProperties=path=>shown=path;
        foreach(string ext in new[]{"001","../zip","rar.exe",null}) {
            blocked=false;
            try {links.SetUpFromFile(null,ext,null);}catch(ArgumentException){blocked=true;}
            Check(blocked && shown==null && links.Installed==null,"Invalid extension "+ext);
        }
        var damaged=new Associations(key,Path.Combine(root,"MoaZip.exe"));
        string sample=Path.Combine(root,"Associations","MoaZip-Default.rar");
        Directory.CreateDirectory(Path.GetDirectoryName(sample));
        foreach(string kind in new[]{"missing","nonempty","directory"}) {
            if(kind=="nonempty")File.WriteAllText(sample,"keep");
            if(kind=="directory")Directory.CreateDirectory(sample);
            blocked=false;
            try {damaged.SetUpFromFile(null,"rar",null);}
            catch(IOException e){blocked=e.Message.Contains("Windows 설정 열기");}
            Check(blocked && shown==null && links.Installed==null && launched==null,"Invalid settings file "+kind);
            if(kind=="nonempty") {
                Check(File.ReadAllText(sample)=="keep","Preserve unexpected contents");
                File.Delete(sample);
            }
        }
        links.SetUpFromFile(null,"zip",null);
        Check(links.Here && launched==null && shown==Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Associations","MoaZip-Default.zip"),"Properties only");
        using(var table=key.OpenSubKey(@"Software\MoaZip\Capabilities\FileAssociations"))
            Check(table.ValueCount==1 && table.GetValue(".zip")!=null,"Single file registration");
        links.Unregister();
        links.SetUpDefault("zip");
        Check(links.Here && launched==Associations.SettingsUri(Associations.Windows11),"Registration before launch");
        using(var table=key.OpenSubKey(@"Software\MoaZip\Capabilities\FileAssociations"))
            Check(table.ValueCount==1 && (string)table.GetValue(".zip")==Associations.Id("zip") &&
                key.OpenSubKey(@"Software\Classes\.7z")==null,"Only selected extension");
        Associations.TestQuery=(ext,field)=>field==Associations.Field.FriendlyName?"다른 앱":null;
        Check(!links.Read("zip").Current && links.Read("zip").Application=="다른 앱","Registration is not a default");
        Associations.TestQuery=(ext,field)=>ext=="zip" && field==Associations.Field.ProgId?Associations.Id(ext):null;
        Check(links.Read("zip").Current && !links.Read("7z").Current,"Effective default check");
        bool refused=false;
        try {links.Unregister();}catch(IOException){refused=true;}
        Check(refused && links.Here,"Protect active defaults");
        using(var cmd=key.OpenSubKey(@"Software\Classes\MoaZip.Archive.zip\shell\open\command",true))
            cmd.SetValue("","old command");
        links.SetUpFromFile(null,"rar",null);
        Check(!links.Read("zip").Current,"Do not overwrite another extension or trust a stale command");
        links.SetUpDefault("zip");
        Check(links.Read("zip").Current,"Repair selected command");
        Associations.TestQuery=null;
        refused=false;
        try {links.SetUpDefault("001");}catch(ArgumentException){refused=true;}
        Check(refused,"Unsupported extension");
        launched=null;
        foreach(string ext in Formats.Extensions) {
            shown=null;
            links.SetUpFromFile(null,ext,null);
            Check(links.Here && launched==null && shown==Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Associations","MoaZip-Default."+ext) && new FileInfo(shown).Length==0,"Properties only "+ext);
        }
        Console.WriteLine("18 properties paths, missing/changed files and isolated registration PASS");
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
        shown=null;
        relocated.SetUpFromFile(null,"zip",()=>false);
        Check(shown==null && links.Here,"Cancel relocation before properties");
        refused=false;
        try {relocated.SetUpDefault("zip");}catch(IOException){refused=true;}
        Check(refused && links.Here,"Explicit relocation");
        launched=null;
        relocated.SetUpDefault("zip",()=>false);
        Check(launched==null && links.Here,"Cancel relocation without launching settings");
        relocated.SetUpDefault("zip",()=>true);
        Check(launched!=null,"Confirmed relocation launches settings");
        Check(!links.Here && relocated.Here,"Relocate");
        using(var cmd=key.OpenSubKey(@"Software\Classes\MoaZip.Archive.7z\shell\open\command"))
            Check(((string)cmd.GetValue("")).Contains("다른 경로.exe"),"Relocate existing commands");
        relocated.Unregister();
        using(var ext=key.OpenSubKey(@"Software\Classes\.zip"))
        using(var list=ext.OpenSubKey("OpenWithProgids")) {
            Check((string)ext.GetValue("")=="Other.Handler" && list.ValueCount==1 && (string)list.GetValue("Other.Prog")=="keep","Preserve other handlers");
        }
        Check(links.Installed==null && key.OpenSubKey(@"Software\Classes\MoaZip.Archive.zip")==null,"Remove");
        using(var conflict=key.CreateSubKey(@"Software\Classes\MoaZip.Archive.zip"))conflict.SetValue("","foreign");
        refused=false;
        try {links.SetUpDefault("zip");}catch(IOException){refused=true;}
        Check(refused && links.Installed==null,"Foreign handler");
        Console.WriteLine("18 types, multi-size icons, relocation, unregistration and preservation PASS");
    }
    static void CheckCoverMenu(RegistryKey key) {
        string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"모아집 테스트.exe");
        var menu=new ExplorerMenu(key,exe);
        var options=menu.Read();
        Check(!options.Enabled && options.Selected.Contains("cover") && options.Selected.Contains("attach"),"Default cover menu");
        options.Enabled=true;
        options.Selected.IntersectWith(new[]{"compose","zip","7z","open"});
        menu.Apply(options);
        var old=menu.Read();
        Check(old.Selected.SetEquals(options.Selected) && old.ShowNames,"Keep previous selection");
        old.Selected.Add("cover");old.Selected.Add("attach");
        foreach(MenuLayout layout in Enum.GetValues(typeof(MenuLayout))) {
            old.Layout=layout;menu.Apply(old);
            var saved=menu.Read();
            Check(saved.Selected.SetEquals(old.Selected) && saved.Layout==layout,"Save cover layout");
            bool group=layout==MenuLayout.Group;
            foreach(string kind in new[]{"*","Directory"})foreach(bool attach in new[]{false,true}) {
                string prefix=@"Software\Classes\"+kind+@"\shell\MoaZip.";
                string verb=group?(attach?"99.covermenu":"99.pack"):(attach?"18.attach":"17.cover");
                using(var parent=key.OpenSubKey(prefix+verb)) {
                    if(attach && kind=="Directory"){Check(parent==null,"No folder attachment");continue;}
                    Check(parent!=null,"Missing verb "+verb);
                    string expected=kind=="Directory"?null:attach?ExplorerMenu.CoverQuery:"NOT ("+ExplorerMenu.ArchiveQuery+")";
                    Check((string)parent.GetValue("AppliesTo")==expected,"Filter "+verb);
                    using(var action=group?parent.OpenSubKey(attach?@"shell\02.attach":@"shell\04.cover"):key.OpenSubKey(prefix+verb)) {
                        Check((string)action.GetValue("MUIVerb")== (attach?"이미지 붙이기…":"이미지 붙여 압축하기…") &&
                            (string)action.GetValue("MultiSelectModel")=="Single" && action.GetValue("ExplorerCommandHandler")==null,"Static verb");
                        using(var cmd=action.OpenSubKey("command"))
                            Check((string)cmd.GetValue("")=="\""+exe+"\" --explorer "+(attach?"attach":"cover")+" \"%1\"","Quoted cover command");
                    }
                }
            }
            if(group)using(var other=key.OpenSubKey(@"Software\Classes\*\shell\MoaZip.99.unpack"))
                Check(((string)other.GetValue("AppliesTo")).EndsWith("AND NOT ("+ExplorerMenu.CoverQuery+")") &&
                    other.OpenSubKey(@"shell\02.attach")==null,"Other archives");
            menu.Apply(options);
            Check(menu.Read().Selected.SetEquals(options.Selected),"Restore selected actions");
        }
        old.Enabled=false;menu.Apply(old);
        using(var ext=key.OpenSubKey(@"Software\Classes\.zip"))
            Check(!menu.Read().Enabled && (string)ext.GetValue("")=="Other.Handler","Disable and preserve defaults");
        Console.WriteLine("이미지 붙여 압축하기·기존 ZIP/7Z 이미지 붙이기 등록, 세 레이아웃, 이전 선택 및 기본 앱 보존 통과");
    }
    [STAThread] static int Main(string[] args) {
        Guid idForTest=Guid.NewGuid();
        string tmp="MoaZipTest-"+idForTest.ToString("N");
        bool useTempKey=args.Contains("--temporary-key");
        bool created=false;
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build",tmp)).FullName;
        try {
            using(var key=useTempKey?ShellRegistration.OpenTestKey(idForTest):ShellRegistration.OpenTestHive(root)) {
                created=useTempKey;
                CheckNavigation();
                CheckAssociations(key,root);
                CheckCoverMenu(key);
                if(args.Contains("--associations"))return 0;
                string exe=Path.Combine(root,"프로그램 폴더","MoaZip.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(exe));
                File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"MoaZipMenu.dll"),Path.Combine(Path.GetDirectoryName(exe),"MoaZipMenu.dll"));
                var menu=new ExplorerMenu(key,exe);
                var opts=menu.Read();
                Check(!opts.Enabled,"Initial");
                opts.Enabled=true;opts.ShowNames=false;
                opts.Selected.RemoveWhere(id=>id.StartsWith("each"));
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
                                Check(labels.Contains(prefix+a.Title)==(!a.Multiple && a.ArchiveOnly==(f==zip || f==split) &&
                                    (a.Id!="attach" || f==zip)),"Unexpected menu: "+a.Id);
                            }
                        }
                    }
                }
                opts.Selected.Clear();opts.Selected.Add("zip");opts.Layout=MenuLayout.All;
                menu.Apply(opts);
                using(var zipKey=key.OpenSubKey(@"Software\Classes\*\shell\MoaZip.02.zip")) {
                    Check((string)zipKey.GetValue("MultiSelectModel")=="Single","Single selection");
                    Check(zipKey.GetValue("CommandStateSync")==null,"Single selection registration unchanged");
                    using(var cmd=zipKey.OpenSubKey("command"))
                        Check((string)cmd.GetValue("")=="\""+exe+"\" --explorer zip \"%1\"","Quoting");
                }
                opts.ShowNames=true;
                opts.Selected.Add("7z");
                string one=Path.Combine(root,"1.txt");
                File.WriteAllText(one,"one");
                CheckTitle(one,"1");
                CheckTitle(txt,"노트 & 1");
                CheckTitle(Directory.CreateDirectory(Path.Combine(root,"사진.2026")).FullName,"사진.2026");
                foreach(string file in new[]{".env","README","보고서.최종.txt"}) {
                    string path=Path.Combine(root,file);
                    File.WriteAllText(path,"example");
                    CheckTitle(path,Path.GetFileNameWithoutExtension(file)==""?file:Path.GetFileNameWithoutExtension(file));
                }
                foreach(MenuLayout layout in Enum.GetValues(typeof(MenuLayout))) {
                    opts.Layout=layout;
                    menu.Apply(opts);
                    Check(menu.Read().ShowNames,"Show names");
                    foreach(var pair in ExplorerMenu.Handlers.Where(x=>!x.Key.StartsWith("each"))) {
                        string cls=@"Software\Classes\CLSID\"+pair.Value;
                        using(var server=key.OpenSubKey(cls+@"\InprocServer32"))
                            Check((string)server.GetValue("")==Path.Combine(Path.GetDirectoryName(exe),"MoaZipMenu.dll") &&
                                (string)server.GetValue("ThreadingModel")=="Apartment","Named command registration");
                        foreach(string kind in new[]{"*","Directory"}) {
                            string suffix=layout==MenuLayout.Group?@"99.pack\shell\"+(pair.Key=="zip"?"01.zip":"02.7z"):
                                (pair.Key=="zip"?"02.zip":"03.7z");
                            using(var verb=key.OpenSubKey(@"Software\Classes\"+kind+@"\shell\MoaZip."+suffix))
                                Check((string)verb.GetValue("ExplorerCommandHandler")==pair.Value,"Named verb");
                        }
                    }
                }
                opts.ShowNames=false;
                menu.Apply(opts);
                foreach(string id in ExplorerMenu.Handlers.Values)
                    Check(key.OpenSubKey(@"Software\Classes\CLSID\"+id)==null,"Remove handler");
                Check(!menu.Read().ShowNames,"Static mode");
                CheckMultiple(one);CheckMultiple(zip);CheckMultiple(Path.GetDirectoryName(exe));CheckMultiple(one,txt);CheckMultiple(zip,split);CheckMultiple(zip,txt);
                opts.Selected.Clear();
                foreach(var action in ExplorerAction.All.Where(a=>a.Multiple))opts.Selected.Add(action.Id);
                opts.Layout=MenuLayout.Primary;
                menu.Apply(opts);
                foreach(string part in new[]{@"AllFilesystemObjects\shell\MoaZip.14.eachzip",@"AllFilesystemObjects\shell\MoaZip.15.each7z",@"AllFilesystemObjects\shell\MoaZip.16.eachfolder"}) {
                    using(var verb=key.OpenSubKey(@"Software\Classes\"+part)) {
                        Check((string)verb.GetValue("CommandStateSync")=="" && verb.GetValueKind("CommandStateSync")==RegistryValueKind.String,
                            "Check visibility before populating the menu: "+part);
                        Check((string)verb.GetValue("MultiSelectModel")=="Player" && verb.OpenSubKey("command")==null &&
                            (string)verb.GetValue("ExplorerCommandHandler")==ExplorerMenu.Handlers[part.Split('.').Last()],"Multi verb");
                    }
                }
                Console.WriteLine("Multi-item visibility before display, selection, registration and static opt-out PASS");
                opts.ShowNames=true;menu.Apply(opts);
                Console.WriteLine("ZIP and 7Z titles, dotted folder, extensionless file, Unicode, escaping, layout, opt-out PASS");
                using(var test=key.CreateSubKey(@"Software\Classes\*\shell\MoaZip.other"))test.SetValue("untouched","true");
                opts.Enabled=false;menu.Apply(opts);
                Check(!menu.Read().Enabled,"Disabled");
                foreach(string id in ExplorerMenu.Handlers.Values)
                    Check(key.OpenSubKey(@"Software\Classes\CLSID\"+id)==null,"Disable handler");
                using(var multi=key.OpenSubKey(@"Software\Classes\AllFilesystemObjects\shell"))
                    Check(multi==null || multi.SubKeyCount==0,"Remove multiple verbs");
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
            if(created)Registry.CurrentUser.DeleteSubKeyTree(@"Software\"+tmp);
            Directory.Delete(root,true);
        }
    }
}
