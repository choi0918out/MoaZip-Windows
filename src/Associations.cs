using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Moa {
    // Advertise supported types. Windows owns the user's choice of default application.
    internal sealed class Associations {
        const string Apps=@"Software\RegisteredApplications";
        const string Cap=@"Software\MoaZip\Capabilities";
        const string Classes=@"Software\Classes\";
        const string Name="모아집";
        const string Marker="MoaZip.Associations.1";
        readonly RegistryKey root;
        readonly string exe;
        internal Associations(RegistryKey user,string executable){root=user;exe=executable;}
        internal static string Id(string ext){return "MoaZip.Archive."+ext;}
        static string Candidates(string ext){return Classes+"."+ext+@"\OpenWithProgids";}
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int change,uint flags,IntPtr a,IntPtr b);
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]
        static extern int AssocQueryString(uint flags,uint kind,string ext,string extra,StringBuilder output,ref uint size);
        internal bool IsDefault(string ext) {
            if(root!=Registry.CurrentUser)return false;
            uint size=512;
            var buffer=new StringBuilder((int)size);
            return AssocQueryString(0,20,"."+ext,null,buffer,ref size)==0 &&
                String.Equals(buffer.ToString(),Id(ext),StringComparison.OrdinalIgnoreCase);
        }
        internal string Installed {
            get {
                using(var cap=root.OpenSubKey(Cap))return cap==null?null:cap.GetValue("MoaZipPath") as string;
            }
        }
        internal bool Here {get{return String.Equals(Installed,exe,StringComparison.OrdinalIgnoreCase);}}
        void Check(string path) {
            using(var key=root.OpenSubKey(path))
                if(key!=null && !Object.Equals(key.GetValue("MoaZipOwner"),Marker))
                    throw new IOException("다른 프로그램이 사용 중인 등록 항목입니다.\n"+path);
        }
        void Preflight(bool enable) {
            Check(Cap);
            using(var apps=root.OpenSubKey(Apps)) {
                object path=apps==null?null:apps.GetValue(Name);
                if(path!=null && !Object.Equals(path,Cap))throw new IOException("같은 이름으로 등록된 다른 앱이 있습니다.");
            }
            foreach(string ext in Formats.Extensions) {
                Check(Classes+Id(ext));
                if(enable && !File.Exists(Formats.IconPath(exe,ext)))
                    throw new IOException("아이콘을 찾을 수 없습니다. 배포 폴더의 icons 폴더를 확인하세요.");
                using(var keys=root.OpenSubKey(Candidates(ext)))
                    if(keys!=null && keys.GetValue(Id(ext))!=null && Installed==null)
                        throw new IOException("기존 연결 항목을 확인하세요.  ."+ext);
            }
        }
        void Register(string path) {
            using(var cap=root.CreateSubKey(Cap)) {
                cap.SetValue("MoaZipOwner",Marker);cap.SetValue("MoaZipPath",path);
                cap.SetValue("ApplicationName",Name);
                cap.SetValue("ApplicationDescription","모아집으로 압축 파일을 열고 풉니다.");
                cap.SetValue("ApplicationIcon","\""+path+"\",0");
                using(var types=cap.CreateSubKey("FileAssociations"))
                foreach(string ext in Formats.Extensions) {
                    string id=Id(ext);
                    using(var prog=root.CreateSubKey(Classes+id)) {
                        prog.SetValue("MoaZipOwner",Marker);
                        prog.SetValue("",Name+" "+ext.ToUpperInvariant()+" 파일");
                        using(var icon=prog.CreateSubKey("DefaultIcon"))
                            icon.SetValue("","\""+Formats.IconPath(path,ext)+"\",0");
                        using(var command=prog.CreateSubKey(@"shell\open\command"))
                            command.SetValue("","\""+path+"\" --explorer open \"%1\"");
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
        void Remove() {
            using(var apps=root.OpenSubKey(Apps,true))
                if(apps!=null && Object.Equals(apps.GetValue(Name),Cap))apps.DeleteValue(Name,false);
            foreach(string ext in Formats.Extensions) {
                using(var choices=root.OpenSubKey(Candidates(ext),true))
                    if(choices!=null)choices.DeleteValue(Id(ext),false);
                DeleteOwned(Classes+Id(ext));
            }
            DeleteOwned(Cap);
        }
        internal void Apply(bool enable) {
            Preflight(enable);
            string old=Installed;
            if(!enable) {
                if(old==null)return;
                string[] current=Formats.Extensions.Where(IsDefault).ToArray();
                if(current.Length>0)throw new IOException("Windows 설정에서 다음 형식의 기본 앱을 먼저 변경하세요.\n."+String.Join(", .",current));
            }
            try {
                if(enable)Register(exe);else Remove();
            } catch(Exception ex) {
                try {if(old==null)Remove();else Register(old);}
                catch(Exception) {throw new IOException("파일 연결 등록을 완료하지 못했습니다. 등록 상태를 확인하세요.\n"+ex.Message,ex);}
                throw;
            } finally {
                if(root==Registry.CurrentUser)SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
            }
        }
        internal string SettingsUri {
            get{return "ms-settings:defaultapps"+(Installed==null?"":"?registeredAppUser="+Uri.EscapeDataString(Name));}
        }
        internal void OpenSettings() {
            Process.Start(new ProcessStartInfo{FileName=SettingsUri,UseShellExecute=true});
        }
        internal void SetUpDefault(Action openSettings) {
            if(!Here)Apply(true);
            openSettings();
        }
    }
    internal sealed partial class Preferences {
        readonly Associations links=new Associations(Registry.CurrentUser,Assembly.GetExecutingAssembly().Location);
        void InitAssociations() {
            Link("Defaults",()=>Prompt.Connections(Host,links));
            Link("MakeDefault",delegate {
                try {links.SetUpDefault(links.OpenSettings);}
                finally {RefreshAssociations();}
            });
            Host.Activated+=delegate{if(page==4)RefreshAssociations();};
        }
        void RefreshAssociations() {
            var types=Find<Panel>("DefaultTypes");
            types.Children.Clear();
            int count=0;
            foreach(string ext in Formats.Extensions) {
                bool active=links.IsDefault(ext);
                if(active)count++;
                var name=new TextBlock{Text=(active?"✓ ":"")+ext.ToUpperInvariant(),FontSize=13,
                    HorizontalAlignment=HorizontalAlignment.Center,FontWeight=active?FontWeights.Bold:FontWeights.Normal};
                name.SetResourceReference(TextBlock.ForegroundProperty,active?"AccentText":"Muted");
                var box=new Border{Child=name,Padding=new Thickness(0,7,0,7),CornerRadius=new CornerRadius(5),Margin=new Thickness(3),
                    ToolTip=active?"모아집으로 열림":"Windows에서 기본 앱 선택"};
                box.SetResourceReference(Border.BackgroundProperty,active?"Selected":"Page");
                types.Children.Add(box);
            }
            Find<TextBlock>("DefaultSummary").Text="모아집으로 여는 형식   "+count+" / "+Formats.Extensions.Length;
            var hint=Find<TextBlock>("DefaultHint");
            try {
                string old=links.Installed;
                hint.Text=(old==null?"이 위치의 모아집을 현재 계정에 등록합니다. ":links.Here?"":"기존 모아집의 등록 경로를 이 버전으로 바꿉니다. ")+
                    "Windows 설정이 열리면 .zip, .7z 등 원하는 형식에서 모아집을 선택하세요.";
                hint.ToolTip=old;
            } catch(System.Security.SecurityException){hint.Text="Windows에서 등록 상태를 확인할 수 없습니다.";}
              catch(UnauthorizedAccessException){hint.Text="Windows에서 등록 상태를 확인할 수 없습니다.";}
        }
    }
    internal partial class App {
        void ConfigureAssociations() {
            try {Prompt.Connections(Window,new Associations(Registry.CurrentUser,Assembly.GetExecutingAssembly().Location));}
            catch(Exception ex){Error(ex.Message);}
        }
    }
    internal partial class Prompt {
        internal static void Connections(Window parent,Associations links) {
            var p=new Prompt(parent,"파일 연결","닫기");p.win.Width=568;
            p.Note("모아집을 목록에 등록한 뒤 Windows 설정에서 원하는 형식을 선택하세요.");
            var status=new TextBlock{FontWeight=FontWeights.SemiBold,Foreground=p.Tone("AccentText")};
            p.body.Children.Add(new Border{Background=p.Tone("Soft"),Child=status,
                Padding=new Thickness(12,10,12,10),CornerRadius=new CornerRadius(8),Margin=new Thickness(0,8,0,10)});
            var icons=new System.Windows.Controls.Primitives.UniformGrid{Columns=6,Margin=new Thickness(0,8,0,8)};
            var names=new TextBlock[Formats.Extensions.Length];
            for(int i=0;i<names.Length;i++) {
                string ext=Formats.Extensions[i];
                var cell=new StackPanel{Margin=new Thickness(0,5,0,5)};
                cell.Children.Add(new Image{Source=Formats.Image("file."+ext),Width=36,Height=36});
                names[i]=new TextBlock{Text="."+ext,HorizontalAlignment=HorizontalAlignment.Center,FontSize=13};
                cell.Children.Add(names[i]);icons.Children.Add(cell);
            }
            p.body.Children.Add(new Border{Background=p.Tone("Surface"),CornerRadius=new CornerRadius(8),
                Child=new ScrollViewer{Content=icons,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                    MaxHeight=Math.Max(105,SystemParameters.WorkArea.Height-385)}});
            p.Note("모아집이 기본 앱인 형식에는 초록색 체크가 표시됩니다.\n이동·삭제 전에는 기본 앱을 바꾸고 등록을 해제하세요.");
            var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0)};
            var register=new Button{Content="목록에 등록"};
            var settings=new Button{Content="Windows 기본 앱 설정",Margin=new Thickness(8,0,8,0)};
            var remove=new Button{Content="등록 해제"};
            actions.Children.Add(register);actions.Children.Add(settings);actions.Children.Add(remove);p.body.Children.Add(actions);
            Action refresh=delegate {
                string installed=links.Installed;
                bool here=links.Here;
                status.Text=here?"현재 계정에 등록됨":installed==null?"아직 등록하지 않았습니다.":"다른 위치의 모아집이 등록돼 있습니다.";
                status.ToolTip=installed;
                register.Content=installed==null?"목록에 등록":here?"다시 등록":"현재 위치로 변경";
                remove.IsEnabled=installed!=null;
                for(int i=0;i<names.Length;i++) {
                    bool active=links.IsDefault(Formats.Extensions[i]);
                    names[i].Foreground=active?p.Tone("AccentText"):p.Tone("Muted");
                    names[i].FontWeight=active?FontWeights.Bold:FontWeights.Normal;
                    names[i].Text=(active?"✓ ":"")+"."+Formats.Extensions[i];
                }
            };
            Action<Action> apply=action=>{
                try {action();refresh();}
                catch(Exception ex){MessageBox.Show(p.win,ex.Message,"파일 연결",MessageBoxButton.OK,MessageBoxImage.Warning);}
            };
            register.Click+=delegate{apply(()=>links.Apply(true));};
            remove.Click+=delegate{apply(()=>links.Apply(false));};
            settings.Click+=delegate{apply(links.OpenSettings);};
            p.win.Activated+=delegate{refresh();};
            refresh();p.Show(null,false);
        }
    }
}
