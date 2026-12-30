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
            new ExplorerAction("test","무결성 검사",true)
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

    // Only ZIP/7Z can opt into a dynamic title. All other verbs remain static.
    internal sealed class ExplorerMenu {
        const string Owner="MoaZip.Explorer.1";
        const string Files=@"*\shell\MoaZip.";
        const string Folders=@"Directory\shell\MoaZip.";
        const string ClassPath=@"Software\Classes\";
        internal static readonly Dictionary<string,string> Handlers=new Dictionary<string,string>{
            {"zip","{C7E8CE16-893E-4E40-A94F-BBF7598F0551}"},
            {"7z","{9EC4F63A-6D4E-4686-8F76-0EA6CDDF01CF}"}
        };
        string MenuLibrary {get{return Path.Combine(Path.GetDirectoryName(exe),"MoaZipMenu.dll");}}
        readonly RegistryKey user;
        readonly string exe;
        internal static readonly string ArchiveQuery="("+
            String.Join(" OR ",Archive.Filter.Split('|')[1].Split(';').Select(p=>"System.FileName:~>\""+p.Substring(1)+"\""))+")";
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int change,uint flags,IntPtr item1,IntPtr item2);
        internal ExplorerMenu(RegistryKey root,string path) {user=root;exe=path;}
        internal static ExplorerMenu Current() {
            return new ExplorerMenu(Registry.CurrentUser,Assembly.GetExecutingAssembly().Location);
        }
        // Explorer sorts independent static verbs by key name.
        static string Verb(string id) {
            int index=Array.FindIndex(ExplorerAction.All,a=>a.Id==id);
            return (index<0?"99":(index+1).ToString("D2"))+"."+id;
        }
        static IEnumerable<string> Keys() {
            foreach(var a in ExplorerAction.All) {
                yield return Files+Verb(a.Id);
                if(!a.ArchiveOnly)yield return Folders+Verb(a.Id);
            }
            yield return Files+Verb("pack");yield return Folders+Verb("pack");yield return Files+Verb("unpack");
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
            if(options.ShowNames && Handlers.TryGetValue(a.Id,out handler))
                key.SetValue("ExplorerCommandHandler",handler);
            using(var command=key.CreateSubKey("command"))
                command.SetValue("","\""+exe+"\" --explorer "+a.Id+" \"%1\"");
        }
        void Write(string prefix,bool archive,ExplorerOptions options) {
            var actions=ExplorerAction.All.Where(a=>a.ArchiveOnly==archive && options.Selected.Contains(a.Id));
            foreach(var group in actions.GroupBy(a=>options.Layout==MenuLayout.Group ||
                (options.Layout==MenuLayout.Primary && !a.Primary)?(archive?"unpack":"pack"):a.Id)) {
                using(var key=user.CreateSubKey(ClassPath+prefix+Verb(group.Key))) {
                    key.SetValue("MoaZipOwner",Owner);
                    key.SetValue("MoaZipPath",exe);
                    key.SetValue("MoaZipShowNames",options.ShowNames?1:0);
                    key.SetValue("MoaZipLayout",(int)options.Layout);
                    key.SetValue("MoaZipActions",options.Selected.ToArray());
                    if(prefix==Files)key.SetValue("AppliesTo",archive?ArchiveQuery:"NOT ("+ArchiveQuery+")");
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
                bool keep=options.Enabled && options.ShowNames && options.Selected.Contains(pair.Key);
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
            Write(Files,false,options);Write(Folders,false,options);Write(Files,true,options);
        }
        internal void Apply(ExplorerOptions options) {
            if(options.Enabled && !ExplorerAction.All.Any(a=>options.Selected.Contains(a.Id)))
                throw new IOException("표시할 메뉴를 하나 이상 선택해 주세요.");
            var before=Read();
            foreach(string id in Handlers.Values)
                using(var cls=user.OpenSubKey(ClassKey(id)))if(cls!=null)CheckOwner(cls);
            if(options.Enabled && options.ShowNames && Handlers.Keys.Any(options.Selected.Contains) && !File.Exists(MenuLibrary))
                throw new IOException("MoaZipMenu.dll을 찾을 수 없습니다. 배포 폴더를 확인하거나 결과 파일명 표시를 끄세요.");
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
        internal async void Start(string[] args) {
            if(args.Length==0 || args[0]!="--explorer"){Receive(args);return;}
            try {
                var action=args.Length==3?ExplorerAction.All.FirstOrDefault(a=>a.Id==args[1]):null;
                if(action==null)throw new IOException("탐색기에서 항목 하나를 선택해 주세요.");
                string path=Path.GetFullPath(args[2]).TrimEnd('\\');
                if(!File.Exists(path) && !Directory.Exists(path))throw new IOException("선택한 파일이나 폴더를 찾을 수 없습니다.");
                if(action.ArchiveOnly) {
                    if(!File.Exists(path) || !Archive.Known(path))throw new IOException("지원되는 압축 파일을 선택해 주세요.");
                    if(!await OpenArchive(path))return;
                    switch(action.Id) {
                        case "open":return;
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
