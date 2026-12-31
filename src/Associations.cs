using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Moa {
    // Only the packaged application is built with access to the real shell registration root.
    internal static class ShellRegistration {
#if MOAZIP_RELEASE
        internal static RegistryKey User {get{return Registry.CurrentUser;}}
        internal static RegistryKey Validate(RegistryKey key) {
            if(key!=User)throw new InvalidOperationException();
            return key;
        }
#else
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
        static extern int RegLoadAppKey(string file,out Microsoft.Win32.SafeHandles.SafeRegistryHandle key,
            int access,int options,int reserved);
        internal static RegistryKey User {get;private set;}
        internal static RegistryKey OpenTestKey(Guid id) {
            return User=Registry.CurrentUser.CreateSubKey(@"Software\MoaZipTest-"+id.ToString("N"));
        }
        internal static RegistryKey OpenTestHive(string directory) {
            Microsoft.Win32.SafeHandles.SafeRegistryHandle handle;
            string file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".hiv");
            int error=RegLoadAppKey(file,out handle,0x2001F,1,0); // KEY_READ | KEY_WRITE, REG_PROCESS_APPKEY
            if(error!=0)throw new System.ComponentModel.Win32Exception(error);
            return User=RegistryKey.FromHandle(handle);
        }
        internal static RegistryKey Validate(RegistryKey key) {
            if(key==null || key!=User)throw new InvalidOperationException("테스트에서는 임시 등록 키만 사용할 수 있습니다.");
            return key;
        }
#endif
    }

    internal sealed class Associations {
        const string Apps=@"Software\RegisteredApplications";
        const string Cap=@"Software\MoaZip\Capabilities";
        const string Table=Cap+@"\FileAssociations";
        const string Classes=@"Software\Classes\";
        const string Name="모아집";
        const string Marker="MoaZip.Associations.1";
        const string Settings="ms-settings:defaultapps";
        readonly RegistryKey root;
        readonly string exe;
        internal Associations(RegistryKey user,string executable) {
            root=ShellRegistration.Validate(user);exe=executable;
        }
        internal static string Id(string ext){return "MoaZip.Archive."+ext;}
        static string Candidates(string ext){return Classes+"."+ext+@"\OpenWithProgids";}
        static string Command(string path){return "\""+path+"\" --explorer open \"%1\"";}
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int change,uint flags,IntPtr a,IntPtr b);
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]
        static extern int AssocQueryString(uint flags,uint kind,string ext,string extra,StringBuilder output,ref uint size);
        internal enum Field : uint {Executable=2,FriendlyName=4,ProgId=20}
#if !MOAZIP_RELEASE
        internal static Func<string,Field,string> TestQuery {get;set;}
        internal static Action<string> TestLaunch {get;set;}
        internal static Action<string> TestProperties {get;set;}
#endif
        static string Query(string ext,Field field) {
#if MOAZIP_RELEASE
            uint size=512;
            var buffer=new StringBuilder((int)size);
            int result=AssocQueryString(0,(uint)field,"."+ext,null,buffer,ref size);
            if(result==1 && size>buffer.Capacity && size<=32768) {
                buffer.EnsureCapacity((int)size);
                result=AssocQueryString(0,(uint)field,"."+ext,null,buffer,ref size);
            }
            return result==0 && buffer.Length>0?buffer.ToString():null;
#else
            return TestQuery==null?null:TestQuery(ext,field);
#endif
        }
        internal sealed class Status {
            public string Format {get;set;}
            public string Application {get;set;}
            public System.Windows.Media.ImageSource Icon {get;set;}
            internal bool Current;
        }
        internal Status Read(string ext) {
            string prog=Query(ext,Field.ProgId);
            string path=Query(ext,Field.Executable);
            bool owned=Same(prog,Id(ext));
            bool current=owned?HasCommand(ext,exe) && (path==null || Same(path,exe)):Same(path,exe);
            string app=current?Name:owned?"모아집 (경로 확인)":Query(ext,Field.FriendlyName);
            if(String.IsNullOrWhiteSpace(app))app=String.IsNullOrEmpty(path)?"확인 불가":Path.GetFileName(path);
            return new Status{Format=ext.ToUpperInvariant(),Icon=Formats.Image("file."+ext),Application=app,Current=current};
        }
        string Value(string path,string name) {
            using(var key=root.OpenSubKey(path))return key==null?null:key.GetValue(name) as string;
        }
        internal string Installed {get{return Value(Cap,"MoaZipPath");}}
        internal bool Here {get{return Same(Installed,exe);}}
        bool HasCommand(string ext,string path) {
            return Same(Value(Classes+Id(ext)+@"\shell\open\command",""),Command(path));
        }
        string[] Registered() {
            using(var table=root.OpenSubKey(Table))
                return table==null?new string[0]:Formats.Extensions.Where(ext=>Same(table.GetValue("."+ext) as string,Id(ext))).ToArray();
        }
        void Check(string path) {
            using(var key=root.OpenSubKey(path))
                if(key!=null && !Object.Equals(key.GetValue("MoaZipOwner"),Marker))
                    throw new IOException("다른 프로그램이 사용 중인 등록 항목입니다.\n"+path);
        }
        void Preflight(string[] extensions,bool enable) {
            Check(Cap);
            using(var apps=root.OpenSubKey(Apps)) {
                object path=apps==null?null:apps.GetValue(Name);
                if(path!=null && !Object.Equals(path,Cap))throw new IOException("같은 이름으로 등록된 다른 앱이 있습니다.");
            }
            foreach(string ext in extensions) {
                Check(Classes+Id(ext));
                if(enable && !File.Exists(Formats.IconPath(exe,ext)))
                    throw new IOException("아이콘을 찾을 수 없습니다. 배포 폴더의 icons 폴더를 확인하세요.");
                string association=Value(Table,"."+ext);
                if(association!=null && !Same(association,Id(ext)))throw new IOException("기존 연결 항목을 확인하세요.  ."+ext);
                using(var keys=root.OpenSubKey(Candidates(ext)))
                    if(keys!=null && keys.GetValue(Id(ext))!=null && association==null)
                        throw new IOException("기존 연결 항목을 확인하세요.  ."+ext);
            }
        }
        void Register(string path,string[] extensions) {
            using(var cap=root.CreateSubKey(Cap)) {
                cap.SetValue("MoaZipOwner",Marker);cap.SetValue("MoaZipPath",path);
                cap.SetValue("ApplicationName",Name);
                cap.SetValue("ApplicationDescription","압축을 풀지 않고 모아집에서 파일 목록을 봅니다.");
                cap.SetValue("ApplicationIcon","\""+path+"\",0");
                using(var types=cap.CreateSubKey("FileAssociations"))
                foreach(string ext in extensions) {
                    string id=Id(ext);
                    using(var prog=root.CreateSubKey(Classes+id)) {
                        prog.SetValue("MoaZipOwner",Marker);
                        prog.SetValue("",Name+" "+ext.ToUpperInvariant()+" 파일");
                        using(var icon=prog.CreateSubKey("DefaultIcon"))
                            icon.SetValue("","\""+Formats.IconPath(path,ext)+"\",0");
                        using(var shell=prog.CreateSubKey("shell")) {
                            shell.SetValue("","open");
                            using(var command=shell.CreateSubKey(@"open\command"))
                                command.SetValue("",Command(path));
                        }
                        using(var application=prog.CreateSubKey("Application")) {
                            application.SetValue("ApplicationName",Name);
                            application.SetValue("ApplicationIcon","\""+path+"\",0");
                        }
                    }
                    using(var choices=root.CreateSubKey(Candidates(ext)))
                        choices.SetValue(id,new byte[0],RegistryValueKind.None);
                    types.SetValue("."+ext,id);
                }
            }
            using(var apps=root.CreateSubKey(Apps))apps.SetValue(Name,Cap);
        }
        void DeleteOwned(string path) {
            using(var key=root.OpenSubKey(path))
                if(key==null || !Object.Equals(key.GetValue("MoaZipOwner"),Marker))return;
            root.DeleteSubKeyTree(path,false);
        }
        void Remove(string[] extensions,bool all) {
            foreach(string ext in extensions) {
                using(var choices=root.OpenSubKey(Candidates(ext),true))
                    if(choices!=null)choices.DeleteValue(Id(ext),false);
                using(var table=root.OpenSubKey(Table,true))
                    if(table!=null)table.DeleteValue("."+ext,false);
                DeleteOwned(Classes+Id(ext));
            }
            if(!all)return;
            using(var apps=root.OpenSubKey(Apps,true))
                if(apps!=null && Object.Equals(apps.GetValue(Name),Cap))apps.DeleteValue(Name,false);
            DeleteOwned(Cap);
        }
        void Change(string ext,bool remove) {
            if(ext!=null && !Formats.Extensions.Contains(ext))throw new ArgumentException("지원하지 않는 확장자입니다.");
            string old=Installed;
            if(old==null && ext==null)return;
            if(ext!=null && old!=null && !Same(old,exe))
                throw new IOException("기존 등록 경로를 먼저 현재 위치로 변경하세요.");
            string[] before=Registered();
            string[] target=ext==null?before:new[]{ext};
            Preflight(target,!remove);
            if(remove) {
                string[] current=target.Where(e=>Same(Query(e,Field.ProgId),Id(e)) || Same(Query(e,Field.Executable),old)).ToArray();
                if(current.Length>0)throw new IOException("Windows 설정에서 다음 형식의 기본 앱을 먼저 변경하세요.\n."+String.Join(", .",current));
            }
            try {
                if(remove)Remove(target,true);else Register(exe,target);
            } catch(Exception ex) {
                try {
                    Remove(target.Except(before).ToArray(),old==null);
                    if(old!=null)Register(old,target.Intersect(before).ToArray());
                } catch(Exception) {throw new IOException("파일 연결 등록을 완료하지 못했습니다. 등록 상태를 확인하세요.\n"+ex.Message,ex);}
                throw;
            } finally {
                if(root==Registry.CurrentUser)SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
            }
        }
        internal void Relocate(){Change(null,false);}
        internal void Unregister(){Change(null,true);}
        internal static readonly bool Windows11=FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory,"kernel32.dll")).FileBuildPart>=22000;
        internal static string SettingsUri(bool windows11) {
            return Settings+(windows11?"?registeredAppUser="+Uri.EscapeDataString(Name):"");
        }
        internal static string Guide(string ext,bool current) {
            if(current)return "더블클릭하면 압축을 풀지 않고 모아집에서 파일 목록이 열립니다.";
            return "설정용 ."+ext+" 파일의 속성 창이 열립니다.\n연결 프로그램 → 변경 → 모아집 → 확인";
        }
        bool Prepare(string ext,Func<bool> confirmMove) {
            if(ext==null || !Formats.Extensions.Contains(ext))throw new ArgumentException("지원하지 않는 확장자입니다.");
            if(Installed!=null && !Here && confirmMove!=null) {
                if(!confirmMove())return false;
                Relocate();
            }
            Change(ext,false);
            return true;
        }
#if MOAZIP_RELEASE
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool SHObjectProperties(IntPtr owner,uint kind,string path,string page);
#endif
        static void CheckFile(string path) {
            const string message="설정용 파일을 확인할 수 없습니다. 배포본의 Associations 폴더를 복원하거나 ‘Windows 설정 열기’를 이용하세요.";
            try {
                if(Formats.IsAssociationFile(path))return;
            } catch(Exception e) {
                if(!(e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException))throw;
                throw new IOException(message,e);
            }
            throw new IOException(message);
        }
        internal void SetUpFromFile(Window owner,string ext,Func<bool> confirmMove) {
            string file=Formats.AssociationPath(Path.GetDirectoryName(exe),ext);
            CheckFile(file);
            if(!Prepare(ext,confirmMove))return;
            // The user may have spent time in the relocation prompt.
            CheckFile(file);
#if MOAZIP_RELEASE
            const uint SHOP_FILEPATH=2;
            if(!SHObjectProperties(new System.Windows.Interop.WindowInteropHelper(owner).Handle,SHOP_FILEPATH,file,null))
                throw new IOException("파일 속성을 열지 못했습니다. ‘Windows 설정 열기’를 이용하세요.");
#else
            if(TestProperties!=null)TestProperties(file);
#endif
        }
        internal void SetUpDefault(string ext,Func<bool> confirmMove=null) {
            if(!Prepare(ext,confirmMove))return;
#if MOAZIP_RELEASE
            var navigation=Windows11?null:new DefaultNavigation(ext);
            try {
                Process.Start(new ProcessStartInfo{FileName=SettingsUri(Windows11),UseShellExecute=true});
                if(navigation!=null)navigation.Start();
            } catch(System.ComponentModel.Win32Exception) {
                if(!Windows11)throw;
                Process.Start(new ProcessStartInfo{FileName=Settings,UseShellExecute=true});
            }
#else
            if(TestLaunch!=null)TestLaunch(SettingsUri(Windows11));
#endif
        }
    }

    internal sealed partial class Preferences {
        readonly Associations links=new Associations(ShellRegistration.User,Assembly.GetExecutingAssembly().Location);
        string selectedType="zip";
        void InitAssociations() {
            Link("RefreshDefaults",RefreshAssociations);
            Link("MakeDefault",delegate {
                try {links.SetUpFromFile(Host,selectedType,ConfirmMove);}
                finally {RefreshAssociations();}
            });
            Link("OpenDefaultSettings",delegate {
                try {links.SetUpDefault(selectedType,ConfirmMove);}
                finally {RefreshAssociations();}
            });
            Link("MoveRegistration",delegate {
                if(ConfirmMove())links.Relocate();
                RefreshAssociations();
            });
            Link("RemoveRegistration",delegate {
                if(MessageBox.Show(Host,"모든 형식의 기본 앱 후보에서 모아집을 제거할까요?","등록 해제",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes)
                    links.Unregister();
                RefreshAssociations();
            });
            Host.Closed+=delegate{DefaultNavigation.Cancel();};
            Host.Activated+=delegate{DefaultNavigation.Cancel();if(page==4)RefreshAssociations();};
        }
        bool ConfirmMove() {
            return MessageBox.Show(Host,"기존에 등록한 모든 형식의 모아집 실행 경로를 현재 위치로 바꿀까요?\n"+links.Installed+
                "\n→ "+Assembly.GetExecutingAssembly().Location,"등록 위치 변경",MessageBoxButton.YesNo,MessageBoxImage.Question,
                MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        void SelectFormat(RadioButton button) {
            selectedType=(string)button.Tag;
            var status=(Associations.Status)button.Content;
            var summary=Find<TextBlock>("DefaultSummary");
            summary.Text="."+selectedType+"   ·   현재 기본 앱   "+status.Application;
            summary.ToolTip=summary.Text;
            summary.SetResourceReference(TextBlock.ForegroundProperty,status.Current?"Success":"Text");
            Find<TextBlock>("DefaultHint").Text=Associations.Guide(selectedType,status.Current);
            Find<Button>("MakeDefault").Content=status.Format+" 기본 앱 변경";
            Find<Button>("MakeDefault").ToolTip="설정용 파일 속성에서 연결 프로그램을 변경하면 모든 ."+selectedType+" 파일에 적용됩니다.";
            Find<Button>("OpenDefaultSettings").ToolTip=Associations.Windows11?
                "Windows 설정에서 ."+selectedType+" → 모아집 → 기본값 설정을 선택하세요.":
                "자동 이동이 안 되면 Windows 설정 → 앱별 기본값 설정 → 모아집 → 관리에서 ."+selectedType+" 옆의 앱을 누르세요.";
        }
        void RefreshAssociations() {
            var types=Find<Panel>("DefaultTypes");
            var registration=Find<TextBlock>("RegistrationStatus");
            var move=Find<Button>("MoveRegistration");
            var remove=Find<Button>("RemoveRegistration");
            var launch=Find<Button>("MakeDefault");
            try {
                string old=links.Installed;
                bool moved=old!=null && !links.Here;
                registration.Text=old==null?"변경할 형식만 현재 계정에 앱 후보로 등록합니다.":moved?
                    "다른 위치의 모아집이 등록되어 있습니다.":"현재 위치의 모아집이 앱 후보로 등록되어 있습니다.";
                registration.ToolTip=old;
                remove.IsEnabled=old!=null;
                move.Visibility=moved?Visibility.Visible:Visibility.Collapsed;
                move.IsEnabled=launch.IsEnabled=Find<Button>("OpenDefaultSettings").IsEnabled=true;
                for(int i=0;i<Formats.Extensions.Length;i++) {
                    string ext=Formats.Extensions[i];
                    if(types.Children.Count==i) {
                        var choice=new RadioButton{GroupName="DefaultType",Tag=ext,Style=(Style)types.FindResource("FormatChoice")};
                        choice.Checked+=delegate{SelectFormat(choice);};
                        types.Children.Add(choice);
                    }
                    var item=(RadioButton)types.Children[i];
                    var status=links.Read(ext);
                    item.Content=status;
                    item.ToolTip="."+ext+"   ·   "+status.Application;
                    AutomationProperties.SetName(item,(string)item.ToolTip);
                    if(ext==selectedType) {
                        if(item.IsChecked==true)SelectFormat(item);
                        else item.IsChecked=true;
                    }
                }
            } catch(Exception ex) {
                if(!(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException))throw;
                registration.Text="Windows에서 등록 상태를 확인할 수 없습니다.";
                registration.ToolTip=ex.Message;
                move.IsEnabled=remove.IsEnabled=launch.IsEnabled=Find<Button>("OpenDefaultSettings").IsEnabled=false;
            }
        }
    }
}
