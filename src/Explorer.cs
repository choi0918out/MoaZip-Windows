using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Moa {
    internal sealed class ExplorerAction {
        internal readonly string Id,Title;
        internal readonly bool ArchiveOnly,Primary;
        internal bool Multiple {get{return Id.StartsWith("each",StringComparison.Ordinal);}}
        ExplorerAction(string id,string title,bool archive=false,bool primary=false) {
            Id=id;Title=title;ArchiveOnly=archive;Primary=primary;
        }
        internal static readonly ExplorerAction[] All={
            new ExplorerAction("compose","모아집으로 압축…",false,true),
            new ExplorerAction("zip","ZIP으로 바로 압축",false,true),
            new ExplorerAction("7z","7Z로 바로 압축",false,true),
            new ExplorerAction("zst","Zstandard로 바로 압축"),
            new ExplorerAction("lz4","LZ4로 바로 압축"),
            new ExplorerAction("password","비밀번호 압축…"),
            new ExplorerAction("split","분할 압축…"),
            new ExplorerAction("open","모아집으로 열기",true,true),
            new ExplorerAction("smart","알아서 풀기",true,true),
            new ExplorerAction("here","여기에 풀기",true,true),
            new ExplorerAction("folder","파일명으로 새 폴더에 풀기",true,true),
            new ExplorerAction("extract","위치 선택해서 풀기…",true),
            new ExplorerAction("test","무결성 검사",true),
            // Append to preserve the registry key numbers used by older versions.
            new ExplorerAction("eachzip","각각 ZIP으로 압축",false,true),
            new ExplorerAction("each7z","각각 7Z로 압축",false,true),
            new ExplorerAction("eachfolder","각각 파일명 폴더에 풀기",true,true),
            new ExplorerAction("cover","이미지 붙여 압축하기…",false,true),
            new ExplorerAction("attach","이미지 붙이기…",true,true)
        };
        internal static string Destination(string source,string format,string folderOverride=null) {
            bool folder=Directory.Exists(source);
            string name=Path.GetFileName(source);
            string stem=folder?name:Path.GetFileNameWithoutExtension(name);
            string suffix="."+format;
            if(format=="zst" || format=="lz4") {
                if(folder || name.EndsWith(".tar",StringComparison.OrdinalIgnoreCase)) {
                    stem=name;suffix=".tar"+suffix;
                } else suffix=Path.GetExtension(name)+suffix;
            }
            if(String.IsNullOrEmpty(stem)){stem=name;suffix="."+format;}
            string parent=OperationDefaults.Resolve(folderOverride,source);
            string path=Archive.SafePath(parent,stem+suffix);
            for(int i=2;File.Exists(path)||Directory.Exists(path);i++)
                path=Archive.SafePath(parent,stem+" ("+i+")"+suffix);
            return path;
        }
    }

    internal enum MenuLayout { Primary, All, Group }
    internal sealed class ExplorerOptions {
        internal bool Enabled;
        internal bool ShowNames=true;
        internal MenuLayout Layout;
        internal string Executable;
        internal HashSet<string> Selected=new HashSet<string>(ExplorerAction.All.Select(a=>a.Id));
    }

    // Multi-selection must reach one process as a whole, even with static single-item labels.
    internal sealed class ExplorerMenu {
        const string Owner="MoaZip.Explorer.1";
        const string Files=@"*\shell\MoaZip.";
        const string Folders=@"Directory\shell\MoaZip.";
        const string Multiple=@"AllFilesystemObjects\shell\MoaZip.";
        const string ClassPath=@"Software\Classes\";
        internal const string CoverQuery="(System.FileName:~>\".zip\" OR System.FileName:~>\".7z\")";
        internal static readonly Dictionary<string,string> Handlers=new Dictionary<string,string>{
            {"zip","{C7E8CE16-893E-4E40-A94F-BBF7598F0551}"},
            {"7z","{9EC4F63A-6D4E-4686-8F76-0EA6CDDF01CF}"},
            {"eachzip","{9E284CBA-73DE-48CD-BB58-A5088B6A8217}"},
            {"each7z","{C4EF53A8-EB27-4A56-9C59-91D7C682A47C}"},
            {"eachfolder","{9292B3F5-E994-4382-90E7-DDE592989265}"}
        };
        static bool UseHandler(ExplorerOptions options,string id) {
            return options.Enabled && options.Selected.Contains(id) && (options.ShowNames || id.StartsWith("each",StringComparison.Ordinal));
        }
        string MenuLibrary {get{return Path.Combine(Path.GetDirectoryName(exe),"MoaZipMenu.dll");}}
        readonly RegistryKey user;
        readonly string exe;
        internal static readonly string ArchiveQuery="("+
            String.Join(" OR ",Archive.Filter.Split('|')[1].Split(';').Select(p=>"System.FileName:~>\""+p.Substring(1)+"\""))+")";
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int change,uint flags,IntPtr item1,IntPtr item2);
        internal ExplorerMenu(RegistryKey root,string path) {user=ShellRegistration.Validate(root);exe=path;}
        internal static ExplorerMenu Current() {
            return new ExplorerMenu(ShellRegistration.User,Assembly.GetExecutingAssembly().Location);
        }
        // Explorer sorts independent static verbs by key name.
        static string Verb(string id) {
            int index=Array.FindIndex(ExplorerAction.All,a=>a.Id==id);
            return (index<0?"99":(index+1).ToString("D2"))+"."+id;
        }
        static IEnumerable<string> Keys() {
            foreach(var a in ExplorerAction.All) {
                if(a.Multiple){yield return Multiple+Verb(a.Id);continue;}
                yield return Files+Verb(a.Id);
                if(!a.ArchiveOnly)yield return Folders+Verb(a.Id);
            }
            yield return Files+Verb("pack");yield return Folders+Verb("pack");yield return Files+Verb("unpack");
            yield return Files+Verb("covermenu");
        }
        static void CheckOwner(RegistryKey key) {
            if((string)key.GetValue("MoaZipOwner")!=Owner)
                throw new IOException("같은 이름의 다른 탐색기 메뉴가 있어 변경하지 않았습니다.\n"+key.Name);
        }
        internal ExplorerOptions Read() {
            var options=new ExplorerOptions();
            foreach(string name in Keys())using(var key=user.OpenSubKey(ClassPath+name)) {
                if(key==null)continue;
                CheckOwner(key);
                if(options.Enabled)continue;
                options.Enabled=true;
                options.ShowNames=(int)key.GetValue("MoaZipShowNames",0)!=0;
                options.Executable=key.GetValue("MoaZipPath") as string;
                int layout=(int)key.GetValue("MoaZipLayout",0);
                if(Enum.IsDefined(typeof(MenuLayout),layout))options.Layout=(MenuLayout)layout;
                var ids=key.GetValue("MoaZipActions") as string[];
                if(ids!=null)options.Selected.IntersectWith(ids);
            }
            return options;
        }
        void Describe(RegistryKey key,string title) {
            key.SetValue("MUIVerb",title);
            key.SetValue("Icon","\""+exe+"\",0");
            key.SetValue("NeverDefault","");
            key.SetValue("MultiSelectModel","Single");
        }
        void Command(RegistryKey key,ExplorerAction a,ExplorerOptions options) {
            Describe(key,a.Title);
            string handler;
            if(UseHandler(options,a.Id) && Handlers.TryGetValue(a.Id,out handler))
                key.SetValue("ExplorerCommandHandler",handler);
            if(a.Multiple) {
                // With CMF_ASYNCVERBSTATE Explorer otherwise inserts disabled placeholders
                // before GetState can hide commands that don't match the selection.
                key.SetValue("CommandStateSync","");
                key.SetValue("MultiSelectModel","Player");
                return;
            }
            using(var command=key.CreateSubKey("command"))
                command.SetValue("","\""+exe+"\" --explorer "+a.Id+" \"%1\"");
        }
        void Write(string prefix,bool archive,ExplorerOptions options,bool coverMenu=false) {
            // Keep multi-item verbs outside static submenus, which can expose single-item
            // commands for a whole selection and skip the individual visibility checks.
            // Filter the parent of a static submenu. Explorer may ignore AppliesTo on children.
            bool split=archive && options.Layout==MenuLayout.Group && options.Selected.Contains("attach");
            if(split && !coverMenu)Write(prefix,true,options,true);
            var actions=ExplorerAction.All.Where(a=>options.Selected.Contains(a.Id) && (!split || coverMenu || a.Id!="attach") &&
                (prefix==Multiple?a.Multiple:!a.Multiple && a.ArchiveOnly==archive));
            foreach(var group in actions.GroupBy(a=>!a.Multiple && (options.Layout==MenuLayout.Group ||
                (options.Layout==MenuLayout.Primary && !a.Primary))?(archive?"unpack":"pack"):a.Id)) {
                using(var key=user.CreateSubKey(ClassPath+prefix+Verb(coverMenu?"covermenu":group.Key))) {
                    key.SetValue("MoaZipOwner",Owner);
                    key.SetValue("MoaZipPath",exe);
                    key.SetValue("MoaZipShowNames",options.ShowNames?1:0);
                    key.SetValue("MoaZipLayout",(int)options.Layout);
                    key.SetValue("MoaZipActions",options.Selected.ToArray());
                    if(prefix==Files)key.SetValue("AppliesTo",coverMenu || group.Key=="attach"?CoverQuery:
                        split?ArchiveQuery+" AND NOT ("+CoverQuery+")":archive?ArchiveQuery:"NOT ("+ArchiveQuery+")");
                    if(group.Key!="pack" && group.Key!="unpack"){Command(key,group.Single(),options);continue;}
                    Describe(key,options.Layout==MenuLayout.Group?"모아집":"모아집 더 보기");
                    key.SetValue("SubCommands","");
                    int index=0;
                    foreach(var action in group)
                        using(var child=key.CreateSubKey(@"shell\"+(++index).ToString("D2")+"."+action.Id))
                            Command(child,action,options);
                }
            }
        }
        static string ClassKey(string id){return ClassPath+@"CLSID\"+id;}
        void UpdateHandlers(ExplorerOptions options) {
            foreach(var pair in Handlers) {
                string path=ClassKey(pair.Value);
                bool keep=UseHandler(options,pair.Key);
                using(var current=user.OpenSubKey(path)) {
                    if(current!=null)CheckOwner(current);
                    else if(!keep)continue;
                }
                if(!keep) {
                    user.DeleteSubKeyTree(path,false);
                    continue;
                }
                using(var cls=user.CreateSubKey(path)) {
                    cls.SetValue("MoaZipOwner",Owner);
                    using(var server=cls.CreateSubKey("InprocServer32")) {
                        server.SetValue("",MenuLibrary);
                        server.SetValue("ThreadingModel","Apartment");
                    }
                }
            }
        }
        void Replace(ExplorerOptions options) {
            UpdateHandlers(options);
            foreach(string name in Keys()) {
                using(var key=user.OpenSubKey(ClassPath+name)) {
                    if(key==null)continue;
                    CheckOwner(key);
                }
                user.DeleteSubKeyTree(ClassPath+name,false);
            }
            if(!options.Enabled)return;
            Write(Files,false,options);Write(Folders,false,options);Write(Files,true,options);Write(Multiple,false,options);
        }
        internal void Apply(ExplorerOptions options) {
            if(options.Enabled && !ExplorerAction.All.Any(a=>options.Selected.Contains(a.Id)))
                throw new IOException("표시할 메뉴를 하나 이상 선택해 주세요.");
            var before=Read();
            foreach(string id in Handlers.Values)
                using(var cls=user.OpenSubKey(ClassKey(id)))if(cls!=null)CheckOwner(cls);
            if(Handlers.Keys.Any(id=>UseHandler(options,id)) && !File.Exists(MenuLibrary))
                throw new IOException("MoaZipMenu.dll을 찾을 수 없습니다. 배포 폴더에서 프로그램과 함께 압축을 풀어 주세요.");
            try { Replace(options); }
            catch(Exception error) {
                try {new ExplorerMenu(user,before.Executable??exe).Replace(before);}
                catch(Exception) {throw new IOException("메뉴 변경을 완료하지 못했습니다. 탐색기 연동 설정을 다시 확인해 주세요.\n"+error.Message,error);}
                throw;
            } finally {
                if(user==Registry.CurrentUser)SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
            }
        }
    }

    internal partial class App {
        bool requirePassword;
        void ConfigureExplorer() {
            try {Prompt.Explorer(Window,ExplorerMenu.Current());}
            catch(Exception ex){Error(ex.Message);}
        }
        internal async Task<bool> QuickExtract(ExtractMode mode) {
            var current=archive;
            bool needs=secret==null && current.Items.Any(e=>e.Encrypted);
            string result=null;
            var plan=PlanOutput(defaults.Conflict);
            return await Run("압축 푸는 중",j=>{
                j.Output=plan;
                string directory=OperationDefaults.Resolve(mode==ExtractMode.Here?null:defaults.ExtractFolder,current.FileName);
                result=current.ExtractInto(directory,mode,j);
            },secret,p=>{
                secret=p;
                CompletedExtraction(result,plan,defaults.OpenAfter(true),false);
            },current.FileName,needs,null,current.InnerName);
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern IntPtr MapViewOfFile(IntPtr mapping,uint access,uint high,uint low,UIntPtr size);
        [DllImport("kernel32.dll")]
        static extern bool UnmapViewOfFile(IntPtr address);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        static string[] ReadSelection(string[] args) {
            long handle;
            int size;
            if(args.Length!=5 || args[2]!="--selection" || !long.TryParse(args[3],out handle) || handle<=0 ||
                !int.TryParse(args[4],out size) || size<4 || size>32*1024*1024 || size%2!=0)
                throw new IOException("탐색기에서 처리할 항목을 여러 개 선택해 주세요.");
            var mapping=new IntPtr(handle);
            var view=MapViewOfFile(mapping,4,0,0,(UIntPtr)size);
            if(view==IntPtr.Zero)throw new IOException("선택 목록을 읽을 수 없습니다. 다시 선택해 주세요.");
            try {
                string paths=Marshal.PtrToStringUni(view,size/2);
                if(paths[paths.Length-1]!='\0')throw new IOException("선택 목록이 올바르지 않습니다.");
                var files=paths.Substring(0,paths.Length-1).Split('\0');
                if(files.Length<2 || files.Any(p=>!Path.IsPathRooted(p) || Path.GetFullPath(p)!=p))
                    throw new IOException("선택한 경로를 확인해 주세요.");
                return files;
            } finally {UnmapViewOfFile(view);CloseHandle(mapping);}
        }
        internal async void Start(string[] args) {
            if(args.Length==0 || args[0]!="--explorer"){Receive(args);return;}
            try {
                var action=args.Length>=3?ExplorerAction.All.FirstOrDefault(a=>a.Id==args[1]):null;
                if(action==null)throw new IOException("탐색기에서 항목 하나를 선택해 주세요.");
                if(action.Multiple) {
                    var files=ReadSelection(args);
                    await RunSeparate(action.Id,files);
                    if(!closing && queue.Count>0 && queue.All(r=>r.State==BatchState.Done))Window.Close();
                    return;
                }
                if(args.Length!=3)throw new IOException("항목 하나를 선택해 주세요.");
                string path=Path.GetFullPath(args[2]).TrimEnd('\\');
                if(!File.Exists(path) && !Directory.Exists(path))throw new IOException("선택한 파일이나 폴더를 찾을 수 없습니다.");
                // Older shell registrations can send a single archive to the compose verb.
                if((action.Id=="compose" || action.Id=="cover") && File.Exists(path) && Archive.Known(path)) {
                    await OpenArchive(path);return;
                }
                if(action.ArchiveOnly) {
                    if(action.Id=="attach" && !path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) &&
                        !path.EndsWith(".7z",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("ZIP 또는 7Z 파일을 선택해 주세요.");
                    if(!File.Exists(path) || !(Archive.Known(path) || (action.Id=="open" && Archive.ImageArchive(path))))
                        throw new IOException("지원되는 압축 파일을 선택해 주세요.");
                    if(!await OpenArchive(path))return;
                    switch(action.Id) {
                        case "open":return;
                        case "attach":AttachCover();return;
                        case "extract":Extract(false,false);return;
                        case "test":Extract(false,true);return;
                    }
                    var mode=action.Id=="smart"?ExtractMode.Smart:action.Id=="here"?ExtractMode.Here:ExtractMode.Folder;
                    if(await QuickExtract(mode))Window.Close();
                    return;
                }
                Switch(2);Add(new[]{path});
                if(paths.Count!=1)return;
                switch(action.Id) {
                    case "compose":return;
                    case "cover":
                        C<ComboBox>("Format").SelectedIndex=0;
                        ChooseCover();return;
                    case "password":
                        requirePassword=true;
                        Text("Heading").Text="비밀번호 압축";
                        C<ComboBox>("Format").SelectedIndex=1;
                        foreach(var item in C<ComboBox>("Format").Items.Cast<ComboBoxItem>().Skip(2))item.IsEnabled=false;
                        Text("PassLabel").Text="비밀번호 (필수)";
                        Options();
                        C<PasswordBox>("Pass").Focus();return;
                    case "split":
                        C<ComboBox>("Format").SelectedIndex=1;
                        C<ComboBox>("Split").SelectedIndex=2;
                        C<ComboBox>("Split").Focus();return;
                }
                string dest=ExplorerAction.Destination(path,action.Id,defaults.PackFolder);
                if(await Run("압축하는 중",j=>Archive.Create(new[]{path},dest,defaults.QuickLevel(action.Id),j),null,p=>{}))
                    Window.Close();
            } catch(Exception ex){if(!closing)Error(ex.Message);}
        }
    }
}
