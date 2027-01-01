using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Moa {
    internal static class UpdateOptions {
        internal static string FileName(string options){return Path.Combine(Path.GetDirectoryName(options),"updates.txt");}
        internal static bool Enabled(string options) {
            try {
                string file=FileName(options);
                return File.Exists(file) && new FileInfo(file).Length==1 && File.ReadAllText(file)=="1";
            } catch(Exception){return false;}
        }
        internal static bool Due(string options,DateTime now) {
            if(!Enabled(options))return false;
            string stamp=Path.ChangeExtension(FileName(options),"last");
            try {
                long ticks;
                if(File.Exists(stamp) && new FileInfo(stamp).Length<32 && long.TryParse(File.ReadAllText(stamp),out ticks) &&
                    ticks<=now.Ticks && ticks>now.AddDays(-1).Ticks)return false;
                Performance.WriteSetting(stamp,now.Ticks.ToString());
                return true;
            } catch(Exception){return false;}
        }
    }

    internal partial class Prompt {
        internal static bool Update(Window owner,string label,bool install) {
            var dialog=new Prompt(owner,"모아집 "+label+(install?" 설치":" 업데이트가 있습니다"),install?"저장 후 업데이트":"업데이트 보기");
            dialog.Note(install?"설정을 저장하고 공식 ZIP을 내려받아 확인한 뒤 모아집을 닫고 같은 위치에서 다시 시작합니다. 다른 모아집 창은 먼저 닫아 주세요.":
                "현재 버전은 "+Release.Current.ToString(3)+"입니다. 설정에서 새 버전을 확인하고 설치할 수 있습니다.");
            dialog.submit.IsDefault=false;
            return dialog.Show(null,true);
        }
    }

    internal partial class App {
        internal Release Latest;
        internal int CheckSerial;
        internal event Action ReleaseChanged;
        internal void Publish(Release release) {
            Latest=release;
            Visible("UpdateNotice",release.Newer);
            Btn("Preferences").ToolTip=release.Newer?"새 버전 "+release.Label+" · 설정에서 업데이트":"설정  Ctrl+Shift+,";
            if(ReleaseChanged!=null)ReleaseChanged();
        }
        internal bool CanRestart {get{return active==null && !batchRunning && !closing && !dragging && mode<2;}}
        internal async void AutoCheck(object sender,EventArgs e) {
            Window.ContentRendered-=AutoCheck;
            int serial=CheckSerial;
            await Task.Delay(1800);
            await CheckAtStartup(serial);
        }
        internal async Task CheckAtStartup(int serial) {
            try {
                if(serial!=CheckSerial || !Window.IsVisible || !await Task.Run(()=>UpdateOptions.Due(optionsPath,DateTime.UtcNow)))return;
                if(serial!=CheckSerial || !Window.IsVisible || !UpdateOptions.Enabled(optionsPath))return;
                var release=await Release.Check(CancellationToken.None);
                if(serial!=CheckSerial || !Window.IsVisible || !UpdateOptions.Enabled(optionsPath))return;
                Publish(release);
                if(release.Newer && CanRestart && mode==0 && Window.IsActive && Window.OwnedWindows.Count==0 &&
                    Prompt.Update(Window,release.Label,false))OpenPreferences(5);
            } catch(Exception) { /* Automatic checks are best effort. */ }
        }
        void FinishUpdate(UpdateHelper helper) {
            bool closed=false;
            EventHandler commit=delegate{closed=true;helper.Commit();};
            Window.Closed+=commit;
            try {
                if(CanRestart)Window.Close();
            } finally {
                if(!closed) {
                    Window.Closed-=commit;
                    Task.Run(()=>helper.Dispose());
                    Error("창을 닫을 수 없어 업데이트를 취소했습니다. 작업을 마친 뒤 다시 시도하세요.");
                }
            }
        }
    }

    internal sealed partial class Preferences {
        internal UpdateHelper Pending;
        readonly CancellationTokenSource stopUpdates=new CancellationTokenSource();
        string updateOptions;
        bool initialAuto;
        void InitUpdates(string options) {
            updateOptions=options;
            initialAuto=UpdateOptions.Enabled(options);
            Find<CheckBox>("AutoUpdate").IsChecked=initialAuto;
            Find<TextBlock>("CurrentVersion").Text=Release.Current.ToString(3);
            Host.Closed+=delegate{stopUpdates.Cancel();};
            Link("ReleasePage",()=>Process.Start(new ProcessStartInfo(Release.Page){UseShellExecute=true}));
        }
        Action SaveUpdates() {
            bool enabled=Find<CheckBox>("AutoUpdate").IsChecked==true;
            if(initialAuto==enabled)return null;
            string file=UpdateOptions.FileName(updateOptions);
            string previous=File.Exists(file)?File.ReadAllText(file):null;
            Performance.WriteSetting(file,enabled?"1":"0");
            return delegate {if(previous==null)File.Delete(file);else Performance.WriteSetting(file,previous);};
        }
        internal void ConnectUpdates(App app) {
            var latest=Find<TextBlock>("LatestVersion");
            var status=Find<TextBlock>("UpdateStatus");
            var check=Find<Button>("CheckUpdate");
            var install=Find<Button>("InstallUpdate");
            var cancel=stopUpdates.Token;
            Action show=delegate {
                Release release=app.Latest;
                bool available=release!=null && release.Newer;
                latest.Text=release==null?"미확인":release.Label;
                install.Visibility=available && release.Digest!=null?Visibility.Visible:Visibility.Collapsed;
                status.Text=release==null?"업데이트를 확인하면 최신 정식 버전이 표시됩니다.":
                    !available?(release.Number==Release.Current?"최신 버전을 사용하고 있습니다.":"현재 버전이 최신 정식 릴리스보다 높습니다."):
                    release.Digest==null?"검증 가능한 x64 ZIP이 없습니다. GitHub 릴리스에서 직접 확인하세요.":
                    !app.CanRestart?"작업을 마치고 처음 화면에서 다시 시도하세요.":"새 버전이 있습니다. 설치를 선택하면 모아집이 다시 시작됩니다.";
                install.IsEnabled=app.CanRestart;
                status.SetResourceReference(TextBlock.ForegroundProperty,available?"AccentText":"Muted");
            };
            app.ReleaseChanged+=show;
            Host.Closed+=delegate{app.ReleaseChanged-=show;};
            show();
            check.Click+=async delegate {
                app.CheckSerial++;
                check.IsEnabled=false;
                install.Visibility=Visibility.Collapsed;
                latest.Text="확인 중…";
                status.Text="GitHub에서 정식 릴리스를 확인하고 있습니다.";
                try {var release=await Task.Run(()=>Release.Check(cancel));if(!cancel.IsCancellationRequested)app.Publish(release);}
                catch(Exception) {
                    latest.Text="확인 실패";
                    status.Text="네트워크 연결을 확인한 후 다시 시도하거나 GitHub 릴리스를 열어 주세요.";
                    status.SetResourceReference(TextBlock.ForegroundProperty,"Failure");
                } finally {check.IsEnabled=true;}
            };
            install.Click+=async delegate {
                Release release=app.Latest;
                if(!app.CanRestart || release==null || !release.Newer || !Prompt.Update(Host,release.Label,true))return;
                var save=Find<Button>("SaveTheme");
                UpdateHelper helper=null;
                try {
                    Find<FrameworkElement>("SettingsSide").IsEnabled=false;
                    Find<FrameworkElement>("PageScroll").IsEnabled=false;
                    save.IsEnabled=false;Find<Button>("Reset").IsEnabled=false;
                    status.Text="공식 ZIP을 내려받고 있습니다. 취소하면 설치를 중단합니다.";
                    var bytes=await Task.Run(async delegate {
                        UpdateFiles.Check(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),Release.Current);
                        return await release.Download(cancel);
                    });
                    cancel.ThrowIfCancellationRequested();
                    status.Text="SHA-256과 배포 파일을 확인하고 있습니다.";
                    helper=await Task.Run(()=>UpdateHelper.Prepare(bytes,cancel));
                    cancel.ThrowIfCancellationRequested();
                    if(!app.CanRestart)throw new InvalidDataException("작업을 마치고 다시 시도하세요.");
                    Pending=helper;
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(Host.DialogResult==true)helper=null;
                    else {Pending=null;status.Text="설정을 저장하지 못해 업데이트를 취소했습니다.";}
                } catch(Exception ex) {
                    status.Text=(ex is InvalidDataException?ex.Message:"다운로드 또는 설치 준비에 실패했습니다. 네트워크와 폴더 쓰기 권한을 확인하세요.")+
                        " GitHub 릴리스에서 직접 설치할 수도 있습니다.";
                    status.SetResourceReference(TextBlock.ForegroundProperty,"Failure");
                } finally {
                    Find<FrameworkElement>("SettingsSide").IsEnabled=true;
                    Find<FrameworkElement>("PageScroll").IsEnabled=true;
                    save.IsEnabled=Theme.Normalize(hex.Text)!=null;Find<Button>("Reset").IsEnabled=true;
                }
                if(helper!=null)await Task.Run(()=>helper.Dispose());
            };
        }
    }
}
