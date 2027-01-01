using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Linq;
using System.Threading;
using System.Net.Http;
using System.Threading.Tasks;
using Moa;

class Interaction {
    static void Click(Button button) {
        if(!button.IsEnabled) throw new Exception("Disabled button: "+button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Remember(StackPanel b,string label){
        var remember=b.Children.OfType<CheckBox>().First();
        remember.IsChecked=true;
        remember.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        b.Children.OfType<TextBox>().Single().Text=label;
    }
    static void Picture(FrameworkElement body,string name) {
        var w=Window.GetWindow(body);
        w.UpdateLayout();
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(w);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using(var f=File.Create(Path.Combine("build",name+".png")))png.Save(f);
    }
    static void Wait(Func<bool> ready) {
        DateTime limit=DateTime.UtcNow.AddSeconds(8);
        while(!ready() && DateTime.UtcNow<limit)
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>Thread.Sleep(10)));
        if(!ready()) throw new Exception("Timeout");
    }
    static void NextDialog(Action<StackPanel> handle,bool cancel=false) {
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
            var win=Application.Current.Windows.OfType<Window>().Single(w=>w.Owner!=null && w.OwnedWindows.Count==0);
            var scroll=win.Content as ScrollViewer;
            var body=(StackPanel)(scroll==null?win.Content:scroll.Content);
            handle(body);
            var buttons=body.Children.OfType<StackPanel>().Last();
            if(cancel) win.DialogResult=false; else Click(buttons.Children.OfType<Button>().Last());
        }));
    }
    sealed class UpdateApi : HttpMessageHandler {
        internal static int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            if(request.RequestUri.AbsoluteUri!=Release.Api)throw new Exception("Unexpected URL");
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage {
                Content=new StringContent("{\"tag_name\":\"v"+Release.Current.ToString(3)+"\",\"prerelease\":false,\"draft\":false,\"assets\":[]}")
            });
        }
    }
    static void PreferencesTest(App app,string root) {
        Window w=app.Window;
        var open=(Button)w.FindName("Preferences");
        string file=Path.Combine(root,"appearance.txt");
        Action<Action<FrameworkElement>> show=action=>{
            Exception failure=null;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
                var win=Application.Current.Windows.OfType<Window>().Single(d=>d.Owner==w);
                try {action((FrameworkElement)win.Content);}
                catch(Exception error){failure=error;}
                finally {if(win.IsVisible)win.Close();}
            }));
            Click(open);
            if(failure!=null)throw failure;
        };
        show(view=>{
            var hex=(TextBox)view.FindName("Hex");
            var modes=(Panel)view.FindName("Themes");
            var swatches=(Panel)view.FindName("Swatches");
            ((RadioButton)modes.Children[1]).IsChecked=true;
            Picture(view,"settings20-light");
            ((RadioButton)modes.Children[2]).IsChecked=true;
            ((RadioButton)swatches.Children[3]).IsChecked=true;
            ((RadioButton)((Panel)view.FindName("Spacing")).Children[0]).IsChecked=true;
            if(!(bool)w.Resources["DarkMode"] || hex.Text!=Theme.Swatches[3] || ((DataGrid)w.FindName("List")).RowHeight!=30)throw new Exception("Live preview");
            Picture(view,"settings20-dark");
            hex.Text="ZZZ";
            if(((Button)view.FindName("SaveTheme")).IsEnabled)throw new Exception("Input validation");
            hex.Text="a42dcc";
            if(app.appearance.Hex!="#A42DCC")throw new Exception("Custom color");
        });
        Release.TestTransport=()=>new UpdateApi();
        Action<int> startup=expected=>{
            var restarted=new App(new Vault(Path.Combine(root,"state")),Path.Combine(root,"performance.txt"));
            try {
                var win=restarted.Window;
                win.ShowInTaskbar=false;win.ShowActivated=false;win.WindowState=WindowState.Minimized;win.Show();
                var task=restarted.CheckAtStartup(restarted.CheckSerial);
                Wait(()=>task.IsCompleted);
                task.GetAwaiter().GetResult();
                if(UpdateApi.Requests!=expected)throw new Exception("Unexpected automatic update request count "+UpdateApi.Requests);
            } finally {restarted.Window.Close();}
        };
        Action<FrameworkElement> manual=view=>{
            int before=UpdateApi.Requests;
            var check=(Button)view.FindName("CheckUpdate");
            Click(check);
            // This callback runs at ApplicationIdle inside a modal preferences window.
            // Pump lower-priority dispatcher operations so the async click can resume.
            var until=DateTime.UtcNow.AddSeconds(8);
            while(!check.IsEnabled && DateTime.UtcNow<until)
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.SystemIdle,new Action(()=>Thread.Sleep(10)));
            if(!check.IsEnabled)throw new Exception("Update button timeout, requests "+UpdateApi.Requests);
            if(UpdateApi.Requests!=before+1 || ((TextBlock)view.FindName("LatestVersion")).Text!=Release.Current.ToString(3))
                throw new Exception("Manual update check");
        };
        startup(0);
        show(view=>{
            Click((Button)view.FindName("Page5"));
            if(((TextBlock)view.FindName("CurrentVersion")).Text!=Release.Current.ToString(3) ||
                ((CheckBox)view.FindName("AutoUpdate")).IsChecked!=false)throw new Exception("Update defaults");
            ((RadioButton)((Panel)view.FindName("Themes")).Children[1]).IsChecked=true;
            Picture(view,"updates212-light");
            manual(view);
            ((RadioButton)((Panel)view.FindName("Themes")).Children[2]).IsChecked=true;
            app.Publish(new Release{Label="3.0",Number=new Version(3,0,0,0),Digest="test"});
            if(!((Button)view.FindName("InstallUpdate")).IsVisible)throw new Exception("Update missing");
            Picture(view,"updates212-dark");
            app.Publish(new Release{Label=Release.Current.ToString(3),Number=Release.Current});
            ((CheckBox)view.FindName("AutoUpdate")).IsChecked=true;
        });
        if(UpdateOptions.Enabled(Path.Combine(root,"operations.txt")))throw new Exception("Update cancel");
        startup(1);
        if(app.appearance.Mode!=ColorMode.System || File.Exists(file) || ((DataGrid)w.FindName("List")).RowHeight!=38)throw new Exception("Cancel theme");
        show(view=>{
            ((RadioButton)((Panel)view.FindName("Themes")).Children[2]).IsChecked=true;
            ((TextBox)view.FindName("Hex")).Text="#3986DE";
            Click((Button)view.FindName("SaveTheme"));
        });
        show(view=>{
            Click((Button)view.FindName("Page5"));
            ((CheckBox)view.FindName("AutoUpdate")).IsChecked=true;
            Click((Button)view.FindName("SaveTheme"));
        });
        startup(2);
        startup(2);
        show(view=>{
            Click((Button)view.FindName("Page5"));
            if(((CheckBox)view.FindName("AutoUpdate")).IsChecked!=true)throw new Exception("Update opt in");
            manual(view);
            Click((Button)view.FindName("Reset"));
            if(((CheckBox)view.FindName("AutoUpdate")).IsChecked!=false)throw new Exception("Update reset");
            Click((Button)view.FindName("SaveTheme"));
        });
        File.Delete(Path.Combine(root,"updates.last"));
        startup(3);
        show(view=>{
            Click((Button)view.FindName("Page5"));
            if(((CheckBox)view.FindName("AutoUpdate")).IsChecked!=false)throw new Exception("Update opt out");
            manual(view);
        });
        Release.TestTransport=null;
        Console.WriteLine("Update opt-in, cancel, restart, daily limit, reset and manual check PASS");
        if(Theme.Load(file).Hex!="#3986DE" || !(bool)w.Resources["DarkMode"])throw new Exception("Save theme");
        show(view=>{
            NextDialog(b=>{Picture(b,"tune20-dark");},true);
            Click((Button)view.FindName("Tune"));
            Click((Button)view.FindName("Reset"));
            if(app.appearance.Mode!=ColorMode.System || app.appearance.Hex!=Theme.Swatches[0])throw new Exception("Reset theme");
        });
        if(app.appearance.Hex!="#3986DE")throw new Exception("Reset cancel");
        show(view=>{
            Click((Button)view.FindName("Page1"));
            var format=(ComboBox)view.FindName("PackFormat");
            var level=(ComboBox)view.FindName("PackLevel");
            format.SelectedIndex=2;
            if(level.IsEnabled || level.SelectedIndex!=1)throw new Exception("TAR setting");
            format.SelectedIndex=4;
            if(!level.IsEnabled || level.SelectedIndex!=0 || ((ComboBoxItem)level.Items[1]).IsEnabled)throw new Exception("LZ4 setting");
            format.SelectedIndex=1;
            ((ComboBox)view.FindName("PackLevel")).SelectedIndex=4;
            Picture(view,"pack21");
            Click((Button)view.FindName("Page2"));
            ((ComboBox)view.FindName("ExtractMethod")).SelectedIndex=1;
            ((ComboBox)view.FindName("ExtractConflict")).SelectedIndex=3;
            ((ComboBox)view.FindName("ExtractFinish")).SelectedIndex=2;
            Picture(view,"unpack21");
            Click((Button)view.FindName("SaveTheme"));
        });
        var saved=OperationDefaults.Load(Path.Combine(root,"operations.txt"));
        if(saved.Format!=1 || saved.Level!=4 || saved.Mode!=ExtractMode.Smart || saved.Conflict!=DuplicateAction.Ask ||
            saved.OpenAfter(false))throw new Exception("Operation settings");
        app.Switch(2);
        if(((ComboBox)w.FindName("Format")).SelectedIndex!=1 || ((ComboBox)w.FindName("Level")).SelectedIndex!=3)throw new Exception("Pack defaults");
        app.Switch(3);
        if(((ComboBox)w.FindName("BatchMode")).SelectedIndex!=1)throw new Exception("Batch defaults");
        app.Switch(0);
        show(view=>{Click((Button)view.FindName("Page2"));Click((Button)view.FindName("Reset"));});
        if(app.defaults.Conflict!=DuplicateAction.Ask)throw new Exception("Reset without save");
        show(view=>{
            Click((Button)view.FindName("Page1"));Click((Button)view.FindName("Reset"));
            Click((Button)view.FindName("Page2"));Click((Button)view.FindName("Reset"));
            Click((Button)view.FindName("SaveTheme"));
        });
        if(app.defaults.Format!=0 || app.defaults.Conflict!=DuplicateAction.Rename)throw new Exception("Reset");
        show(view=>{
            Click((Button)view.FindName("Page4"));
            if(((Panel)view.FindName("DefaultTypes")).Children.Count!=18 || !((Button)view.FindName("MakeDefault")).IsEnabled ||
                ((Button)view.FindName("Reset")).Visibility!=Visibility.Collapsed)throw new Exception("Default app page");
            var choices=((Panel)view.FindName("DefaultTypes")).Children.Cast<RadioButton>().ToArray();
            var change=(Button)view.FindName("MakeDefault");
            var status=(TextBlock)view.FindName("DefaultSummary");
            var guide=(TextBlock)view.FindName("DefaultHint");
            var settings=(Button)view.FindName("OpenDefaultSettings");
            if(!settings.IsVisible || (string)settings.Content!="Windows 설정 열기")throw new Exception("Windows settings shortcut");
            if(choices.Single(c=>c.IsChecked==true)!=choices[0] || (string)change.Content!="ZIP 기본 앱 변경" ||
                !guide.Text.Contains(".zip"))throw new Exception("ZIP priority");
            ((RadioButton)((Panel)view.FindName("Themes")).Children[1]).IsChecked=true;
            choices[2].IsChecked=true;
            Picture(view,"defaults2111-light");
            if(Window.GetWindow(view).ActualHeight>=606 && Window.GetWindow(view).ActualWidth>=780 &&
                ((ScrollViewer)view.FindName("PageScroll")).ScrollableHeight>0)throw new Exception("Unexpected default page scrolling");
            if(choices.Count(c=>c.IsChecked==true)!=1 || !guide.Text.Contains(".rar") ||
                !guide.Text.Contains("연결 프로그램 → 변경 → 모아집 → 확인") ||
                (string)change.Content!="RAR 기본 앱 변경")throw new Exception("Single format");
            string launched=null,shown=null;
            Associations.TestLaunch=uri=>launched=uri;
            Associations.TestProperties=path=>shown=path;
            Click(change);
            if(launched!=null || shown!=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Associations","MoaZip-Default.rar") ||
                !status.Text.Contains("다른 압축 앱"))throw new Exception("Registration cannot report success");
            using(var table=ShellRegistration.User.OpenSubKey(@"Software\MoaZip\Capabilities\FileAssociations"))
                if(table.ValueCount!=1 || table.GetValue(".rar")==null)throw new Exception("Wrong format");
            shown=null;
            Click(settings);
            if(launched!=Associations.SettingsUri(Associations.Windows11) || shown!=null)throw new Exception("Settings fallback");
            ((RadioButton)((Panel)view.FindName("Themes")).Children[2]).IsChecked=true;
            Picture(view,"defaults2111-dark");
            Associations.TestQuery=(ext,field)=>ext=="rar" && field==Associations.Field.ProgId?Associations.Id(ext):
                field==Associations.Field.FriendlyName?"파일 탐색기":null;
            Click((Button)view.FindName("RefreshDefaults"));
            if(!status.Text.Contains("모아집") || choices[2].IsChecked!=true || !guide.Text.Contains("목록") ||
                !change.IsEnabled)throw new Exception("Refresh");
            Console.WriteLine("RAR properties, fallback and refreshed default PASS");
            Click((Button)view.FindName("Page3"));
            ((RadioButton)((Panel)view.FindName("Layouts")).Children[1]).IsChecked=true;
            ((RadioButton)((Panel)view.FindName("IconChoices")).Children[1]).IsChecked=true;
            Picture(view,"layout24");
            if(app.appearance.Layout!=1 || !app.appearance.SystemIcons)throw new Exception("File view preview");
            Click((Button)view.FindName("Dismiss"));
        });
        if(app.appearance.Layout!=0 || app.appearance.SystemIcons)throw new Exception("Cancel layout");
        show(view=>{
            Click((Button)view.FindName("Page3"));
            ((RadioButton)((Panel)view.FindName("Layouts")).Children[2]).IsChecked=true;
            ((RadioButton)((Panel)view.FindName("IconChoices")).Children[1]).IsChecked=true;
            Click((Button)view.FindName("SaveTheme"));
        });
        if(Theme.Load(file).Layout!=2 || !Theme.Load(file).SystemIcons)throw new Exception("Save layout");
        show(view=>{
            Click((Button)view.FindName("Page3"));Click((Button)view.FindName("Reset"));
            Click((Button)view.FindName("SaveTheme"));
        });
        if(Theme.Load(file).Layout!=0 || Theme.Load(file).SystemIcons || Theme.Load(file).Hex!="#3986DE")throw new Exception("Reset layout");
        Console.WriteLine("File layout and icon choices preview, save, cancel and reset PASS");
        Console.WriteLine("Default pack, extract, save, cancel, reset and batch preset PASS");
        Console.WriteLine("Appearance preview, save, reset, shortcut, custom colors, cancel PASS");
    }
    static void LaunchInteraction(App app,string root) {
        var w=app.Window;
        var table=(DataGrid)w.FindName("List");
        var shade=(Border)w.FindName("Shade");
        string dir=Directory.CreateDirectory(Path.Combine(root,"설치 묶음")).FullName;
        string file=Path.Combine(dir,"설치.ExE"),zip=Path.Combine(root,"실행 시험.zip");
        File.WriteAllBytes(file,LaunchTest.Header());
        File.WriteAllText(Path.Combine(dir,"다른.dll"),"함께 풀기");
        Archive.Create(new[]{dir},zip,1,new Job());
        Archive.Mark(zip,"4");
        int calls=0;
        var released=new ManualResetEventSlim(false);
        string folder=null;
        System.Diagnostics.ProcessStartInfo request=null;
        app.ProgramStarter=info=>{
            request=info;folder=info.WorkingDirectory;
            int count=Interlocked.Increment(ref calls);
            if(count==1)throw new System.ComponentModel.Win32Exception(1223);
            if(count==2)throw new System.ComponentModel.Win32Exception(193);
            return delegate {released.Wait(TimeSpan.FromSeconds(8));};
        };
        app.Open(zip);Wait(()=>table.Items.Count==1 && shade.Visibility==Visibility.Collapsed);
        app.OpenRow((Entry)table.Items[0]);
        var item=table.Items.Cast<Entry>().Single(e=>e.Name=="설치.ExE");
        table.SelectedItem=item;
        if(((Button)w.FindName("PreviewItem")).IsEnabled || calls!=0)throw new Exception("EXE 미리보기 비활성화");
        Action<bool> choose=cancel=>{
            NextDialog(body=>{
                var buttons=body.Children.OfType<StackPanel>().Last().Children.OfType<Button>().ToArray();
                var labels=String.Join(" ",body.Children.OfType<TextBlock>().Select(label=>label.Text));
                if(!buttons[0].IsCancel || !buttons[0].IsDefault || buttons[1].IsDefault || !labels.Contains(item.Name) ||
                    !labels.Contains(item.Relative) || !labels.Contains(zip) || !labels.Contains("DLL") || !labels.Contains("전체 풀기") ||
                    !labels.Contains(Entry.Bytes(100+new FileInfo(Path.Combine(dir,"다른.dll")).Length)) || !labels.Contains("여유 공간"))throw new Exception("실행 확인 기본값 및 경로");
                if(cancel)Picture(body,"launch2141");
            },cancel);
            app.OpenRow(item);
        };
        choose(true);
        if(calls!=0 || shade.Visibility!=Visibility.Collapsed)throw new Exception("실행 확인 취소");
        choose(false);
        Click((Button)w.FindName("Cancel"));
        Wait(()=>shade.Visibility==Visibility.Collapsed);
        if(calls!=0)throw new Exception("준비 중 취소");
        choose(false);
        Wait(()=>shade.Visibility==Visibility.Collapsed);
        if(calls!=1 || Directory.Exists(folder))throw new Exception("Windows 취소 후 정리");
        string failure=null;
        app.TestError=message=>failure=message;
        choose(false);
        Wait(()=>shade.Visibility==Visibility.Collapsed);
        app.TestError=null;
        if(calls!=2 || failure==null || !failure.Contains("시작하지 못했습니다") || Directory.Exists(folder))throw new Exception("실행 실패 안내 및 정리");
        choose(false);
        Wait(()=>shade.Visibility==Visibility.Collapsed);
        try {
            if(calls!=3 || request.FileName!=Path.Combine(folder,item.Name) || !Path.IsPathRooted(folder) ||
                Archive.ReadZone(request.FileName)!="4" || !request.UseShellExecute || request.Arguments!="" || request.Verb!="" || Path.GetFileName(folder)!="설치 묶음" ||
                Archive.ReadZone(Path.Combine(folder,"다른.dll"))!="4" || File.ReadAllText(Path.Combine(folder,"다른.dll"))!="함께 풀기")
                throw new Exception("Windows 기본 실행 옵션");
            app.OpenRow(item);
            if(calls!=3 || shade.Visibility!=Visibility.Collapsed)throw new Exception("중복 실행");
        } finally {released.Set();}
        Wait(()=>!Directory.Exists(folder));
        released.Dispose();
        app.Switch(0);
        var closing=new App(new Vault(Path.Combine(root,"종료 상태")),Path.Combine(root,"종료 설정.txt"));
        closing.ProgramStarter=app.ProgramStarter;
        var win=closing.Window;
        win.ShowInTaskbar=false;win.ShowActivated=false;win.WindowState=WindowState.Minimized;win.Show();
        closing.Open(zip);
        var grid=(DataGrid)win.FindName("List");
        Wait(()=>grid.Items.Count==1 && ((Border)win.FindName("Shade")).Visibility==Visibility.Collapsed);
        closing.OpenRow((Entry)grid.Items[0]);
        NextDialog(body=>{});
        closing.OpenRow(grid.Items.Cast<Entry>().Single(e=>e.Name=="설치.ExE"));
        win.Close();
        Wait(()=>!win.IsVisible);
        if(calls!=3)throw new Exception("준비 중 창 닫기");
        Console.WriteLine("EXE 확인, 기본 취소, 준비 중 취소와 종료, Windows 취소 및 시작 실패, 전체 구조와 작업 경로, 중복 방지, 종료 정리 통과");
    }
    static void RepackSettings(Button button,Action<StackPanel> handle,bool cancel=false) {
        var owner=Window.GetWindow(button);
        bool responded=false;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
        timer.Tick+=delegate {
            var dialog=owner.OwnedWindows.OfType<Window>().SingleOrDefault(d=>d.IsVisible);
            if(dialog==null)return;
            timer.Stop();
            var scroll=dialog.Content as ScrollViewer;
            var body=(StackPanel)(scroll==null?dialog.Content:scroll.Content);
            handle(body);
            if(cancel)dialog.DialogResult=false;
            else Click(body.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last());
            responded=true;
        };
        timer.Start();Click(button);Wait(()=>responded);
    }
    static void RepackInteraction(App app,string root) {
        var w=app.Window;
        app.TestError=message=>{throw new Exception("다시 압축 오류 · "+message);};
        var table=(DataGrid)w.FindName("List");
        var original=app.appearance.Copy();
        string folder=Directory.CreateDirectory(Path.Combine(root,"다시 압축 시험")).FullName;
        string top=Path.Combine(folder,"목록.txt"),zip=Path.Combine(folder,"사진 모음.zip");
        var sub=Directory.CreateDirectory(Path.Combine(folder,"한글")).FullName;
        File.WriteAllText(top,"전체 압축 확인");
        File.WriteAllBytes(Path.Combine(sub,"샘플.bin"),new byte[200000]);
        Archive.Create(new[]{sub,top},zip,0,new Job());
        var before=File.ReadAllBytes(zip);
        string taken=Path.Combine(folder,"사진 모음 (다시 압축).7z");
        File.WriteAllText(taken,"기존 파일");
        app.Open(zip);Wait(()=>table.Items.Count==2);
        app.OpenRow(table.Items.Cast<Entry>().Single(e=>e.Folder));
        table.SelectedIndex=0;
        if(!RepackRequest.Change(100,110).Contains("증가") || !RepackRequest.Change(100,100).Contains("변화 없음"))
            throw new Exception("용량 변화");
        foreach(bool classic in new[]{false,true}) {
            app.appearance.Layout=classic?1:0;app.appearance.Mode=classic?ColorMode.Dark:ColorMode.Light;
            app.appearance.Apply(w);app.ApplyFileLayout();
            var button=(Button)w.FindName(classic?"BarRepack":"Repack");
            string target=Path.Combine(folder,classic?"사진 모음 (다시 압축) (2).7z":"사진 모음 (다시 압축).zip");
            string mode=classic?"dark":"light";
            RepackSettings(button,b=>{},true);
            if(File.Exists(target))throw new Exception("취소 후 파일 생성");
            RepackSettings(button,b=>{
                var options=b.Children.OfType<Grid>().Single().Children.OfType<StackPanel>()
                    .SelectMany(s=>s.Children.OfType<ComboBox>()).ToArray();
                var name=b.Children.OfType<DockPanel>().Last().Children.OfType<TextBox>().Single();
                if(options[0].SelectedIndex!=0 || options[1].SelectedIndex!=3 || name.Text!="사진 모음 (다시 압축) (2)")
                    throw new Exception("기본값과 같은 이름 처리");
                if(!classic){options[0].SelectedIndex=1;options[1].SelectedIndex=2;}
                Picture(b,"repack-settings-"+mode);
            });
            bool responded=false;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            timer.Tick+=delegate {
                var dialog=w.OwnedWindows.OfType<Window>().FirstOrDefault(d=>d.IsVisible && d.Content is StackPanel);
                if(dialog==null)return;
                var panel=(StackPanel)dialog.Content;
                if(panel.Children.OfType<TextBlock>().First().Text!="다시 압축 완료")return;
                timer.Stop();
                Picture(panel,"repack-result-"+mode);
                responded=true;
                if(classic)Click(panel.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last());
                else dialog.DialogResult=false;
            };
            timer.Start();
            Wait(()=>responded && ((Border)w.FindName("Shade")).Visibility==Visibility.Collapsed);
            if(classic)Wait(()=>w.Title.Contains(Path.GetFileName(target)));
            if(Archive.Open(target,new Job()).Items.Count!=3 || File.ReadAllText(taken)!="기존 파일" || !File.ReadAllBytes(zip).SequenceEqual(before))
                throw new Exception("전체 다시 압축 결과 또는 원본 보존");
        }
        foreach(string kind in new[]{"JPG","PNG","WebP","기타"}) {
            app.Switch(0);
            bool keep=kind=="JPG";
            app.appearance.Mode=keep?ColorMode.Dark:ColorMode.Light;
            app.appearance.Apply(w);
            string input=Path.Combine(folder,kind+".zip");
            File.Copy(zip,input);
            RepackSample.Wrap(input,kind=="기타"?new byte[13]:RepackSample.Image(kind),
                kind=="JPG"?new byte[0]:new byte[]{1,2});
            var originalBytes=File.ReadAllBytes(input);
            app.Open(input);Wait(()=>table.Items.Count==2 && w.Title.Contains(Path.GetFileName(input)));
            string target=Path.Combine(folder,kind+" (다시 압축)"+(keep?".zip":".7z"));
            RepackSettings((Button)w.FindName("BarRepack"),b=>{
                var choices=b.Children.OfType<StackPanel>().SelectMany(p=>p.Children.OfType<RadioButton>()).ToArray();
                var options=b.Children.OfType<Grid>().Single().Children.OfType<StackPanel>()
                    .SelectMany(s=>s.Children.OfType<ComboBox>()).ToArray();
                var text=String.Join(" ",b.Children.OfType<TextBlock>().Select(t=>t.Text));
                if(kind=="기타") {
                    if(choices.Length!=0 || !text.Contains("부가 데이터") || options[0].SelectedIndex!=0)
                        throw new Exception("부가 데이터 제외 안내");
                    return;
                }
                if(choices.Length!=2 || choices[0].IsChecked!=true || options[0].IsEnabled || options[0].SelectedIndex!=1 ||
                    options[1].SelectedIndex!=3 || !text.Contains(kind+" 이미지") || !text.Contains(Entry.Bytes(RepackSample.Image(kind).Length)))
                    throw new Exception("이미지 종류·크기·기본값");
                choices[1].IsChecked=true;
                if(!options[0].IsEnabled)throw new Exception("이미지 제외 시 압축 형식 선택");
                options[0].SelectedIndex=0;
                if(keep) {
                    choices[0].IsChecked=true;
                    if(options[0].IsEnabled || options[0].SelectedIndex!=1)throw new Exception("다시 붙이기 ZIP 고정");
                }
                Picture(b,"repack2142-settings-"+kind);
            });
            bool responded=false;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            timer.Tick+=delegate {
                var dialog=w.OwnedWindows.OfType<Window>().FirstOrDefault(d=>d.IsVisible && d.Content is StackPanel);
                if(dialog==null)return;
                timer.Stop();
                var panel=(StackPanel)dialog.Content;
                var text=String.Join(" ",panel.Children.OfType<TextBlock>().Select(t=>t.Text));
                if(!text.Contains(keep?"다시 붙이고":"제외했습니다") || !text.Contains("원본 전체") ||
                    (kind=="PNG" && !text.Contains("뒤의 부가 데이터")))throw new Exception("결과 안내");
                Picture(panel,"repack2142-result-"+kind);
                dialog.DialogResult=false;responded=true;
            };
            timer.Start();Wait(()=>responded);
            var result=Archive.Open(target,new Job());
            if(result.Items.Count!=3 || result.InspectRepack(new Job()).Image!=(keep?kind:null) ||
                !File.ReadAllBytes(input).SequenceEqual(originalBytes))throw new Exception("이미지 처리 및 원본 보존");
        }
        app.Switch(0);
        app.TestError=null;
        app.appearance=original;original.Apply(w);app.ApplyFileLayout();
        Console.WriteLine("다시 압축 두 화면, 기본값, 형식·수준 선택, 취소, 전체 처리, 결과 열기, JPG·PNG 보존 선택 및 부가 데이터 안내 통과");
    }
    static void EditInteraction(App app,string root) {
        var w=app.Window;
        var table=(DataGrid)w.FindName("List");
        string zip=Path.Combine(root,"여행 기록.zip");
        string folder=Directory.CreateDirectory(Path.Combine(root,"예약 자료")).FullName;
        string file=Path.Combine(folder,"일정.txt");
        File.WriteAllText(file,"first");
        Archive.Create(new[]{folder},zip,1,new Job());
        var before=File.ReadAllBytes(zip);
        File.WriteAllText(file,"second");
        app.Open(zip);Wait(()=>table.Items.Count==1);
        app.OpenRow((Entry)table.Items[0]);
        bool responded=false;
        Action<string,bool> answer=(name,cancel)=>{
            responded=false;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
            timer.Tick+=delegate{
                var dialog=w.OwnedWindows.OfType<Window>().FirstOrDefault(d=>d.IsVisible && d.Content is StackPanel);
                if(dialog==null)return;
                timer.Stop();
                var panel=(StackPanel)dialog.Content;
                var rows=panel.Children.OfType<ListBox>().Single();
                if(rows.Items.Count==0)throw new Exception("Empty edit list");
                if(name!=null)Picture(panel,name);
                var submit=panel.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last();
                if(name=="delete27" && submit.IsDefault)throw new Exception("Delete is default");
                responded=true;
                if(cancel)dialog.DialogResult=false;
                else Click(submit);
            };
            timer.Start();
        };
        answer(null,true);
        app.ReceiveDrop(new[]{file},table);
        Wait(()=>responded && ((Border)w.FindName("Shade")).Visibility==Visibility.Collapsed);
        if(!before.SequenceEqual(File.ReadAllBytes(zip)))throw new Exception("Cancel edit");
        answer("confirm27",false);
        var task=app.EditArchive("예약 자료",new[]{file},null);
        Wait(()=>task.IsCompleted);
        if(!task.Result || !responded || table.Items.Count!=2 || !table.Items.Cast<Entry>().Any(e=>e.Name=="일정 (2).txt"))
            throw new Exception("Duplicate rename or folder refresh");
        table.SelectAll();
        answer("delete27",false);
        Click((Button)w.FindName("EditDelete"));
        Wait(()=>responded && table.Items.Count==0);
        if(Archive.Open(zip,new Job()).Items.Count!=1 || File.ReadAllText(file)!="second")throw new Exception("Selection delete");
        app.Switch(0);
        Console.WriteLine("Edit cancellation, duplicate prompt, folder refresh, multi-delete and original files PASS");
        foreach(string extension in new[]{"zip","jpeg","png","webp"}) {
            string kind=extension=="png"?"PNG":extension=="webp"?"WebP":"JPG";
            string image=Path.Combine(root,"표지."+(extension=="zip"?"jpg":extension));
            string covered=Path.Combine(root,"표지 편집."+extension);
            byte[] prefix=RepackSample.Image(kind,true);
            File.WriteAllBytes(image,prefix);
            Archive.CreateWithImage(new[]{file},covered,5,new Job(),image);
            if(extension=="jpeg")app.Start(new[]{covered});
            else app.Open(covered);
            Wait(()=>table.Items.Count==1 && ((Border)w.FindName("Shade")).Visibility==Visibility.Collapsed);
            if(!((Button)w.FindName("EditAdd")).IsEnabled || !((Button)w.FindName("EditFolder")).IsEnabled)
                throw new Exception("Image ZIP edit disabled "+extension);
            answer(null,false);
            app.ReceiveDrop(new[]{folder},table);
            Wait(()=>responded && table.Items.Count==2);
            table.SelectAll();
            if(!((Button)w.FindName("EditDelete")).IsEnabled)throw new Exception("Image ZIP delete disabled");
            answer(null,false);
            Click((Button)w.FindName("EditDelete"));
            Wait(()=>responded && table.Items.Count==0);
            if(!prefix.SequenceEqual(File.ReadAllBytes(covered).Take(prefix.Length)) ||
                Archive.Open(covered,new Job()).Items.Count!=0)throw new Exception("Image ZIP delete");
            app.Switch(0);
        }
        Console.WriteLine("Image ZIP open, add buttons, folder drop, delete all and refresh PASS");
    }
    static void CheckOpen(App app,string root) {
        string folder=Directory.CreateDirectory(Path.Combine(root,"더블클릭 테스트")).FullName;
        string input=Path.Combine(folder,"한글 & 공백.txt");
        File.WriteAllText(input,"sample");
        var table=(DataGrid)app.Window.FindName("List");
        foreach(string[] args in new[]{new[]{input},new[]{"--explorer","compose",input}}) {
            app.Switch(0);app.Start(args);
            if(((FrameworkElement)app.Window.FindName("WriteBar")).Visibility!=Visibility.Visible || table.Items.Count!=1)
                throw new Exception("Plain file should compose");
        }
        foreach(string format in new[]{"ZIP","7z"}) {
            string archive=Path.Combine(folder,"문서 & 자료."+format);
            Archive.Create(new[]{input},archive,1,new Job());
            File.Delete(input);
            var before=Directory.GetFileSystemEntries(folder);
            foreach(string[] args in new[]{new[]{archive},new[]{"--explorer","open",archive},new[]{"--explorer","compose",archive}}) {
                app.Switch(0);app.Start(args);
                Wait(()=>table.Items.Count==1 && ((Border)app.Window.FindName("Shade")).Visibility==Visibility.Collapsed);
                if(((FrameworkElement)app.Window.FindName("ReadBar")).Visibility!=Visibility.Visible ||
                    ((Entry)table.Items[0]).Name!=Path.GetFileName(input) || !before.SequenceEqual(Directory.GetFileSystemEntries(folder)))
                    throw new Exception("Archive should open a listing without extraction");
            }
            app.Switch(0);
            File.WriteAllText(input,"sample");
        }
        Console.WriteLine("Direct, open and legacy compose list ZIP and 7Z without extraction, ordinary files compose PASS");
    }
    static void StartupOpen(string root) {
        string home=Directory.CreateDirectory(Path.Combine(root,"startup")).FullName;
        string input=Path.Combine(home,"자료.txt"),zip=Path.Combine(home,"자료.ZIP"),locked=Path.Combine(home,"보호.7z");
        string folder=Directory.CreateDirectory(Path.Combine(home,"폴더.zip")).FullName;
        File.WriteAllText(input,"sample");
        Archive.Create(new[]{input},zip,1,new Job());
        Archive.Create(new[]{input},locked,1,new Job{Secret="test-password"});
        foreach(string[] args in new[]{new[]{zip},new[]{"--explorer","open",zip},new[]{"--explorer","compose",zip},
                                      new[]{input},new[]{"--explorer","compose",folder},new[]{"--explorer","open",locked}}) {
            string source=args.Last();
            bool compose=source==folder || source==input;
            var app=new App(new Vault(home),Path.Combine(home,"performance.txt"),args);
            var win=app.Window;
            var grid=(DataGrid)win.FindName("List");
            var prompt=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
            bool answered=false;
            prompt.Tick+=delegate {
                var dialog=win.OwnedWindows.OfType<Window>().FirstOrDefault(d=>d.IsVisible);
                if(dialog==null)return;
                if(answered)throw new Exception("Repeated password prompt");
                answered=true;
                var body=(StackPanel)dialog.Content;
                body.Children.OfType<PasswordBox>().Single().Password="test-password";
                Click(body.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last());
            };
            if(source==locked)prompt.Start();
            try {
                win.ShowInTaskbar=false;win.ShowActivated=false;win.WindowState=WindowState.Minimized;win.Show();
                Wait(()=>grid.Items.Count==1 && ((Border)win.FindName("Shade")).Visibility==Visibility.Collapsed);
                if((source==locked)!=answered || ((FrameworkElement)win.FindName(compose?"WriteBar":"ReadBar")).Visibility!=Visibility.Visible ||
                   ((Entry)grid.Items[0]).Name!=Path.GetFileName(source==folder?folder:input))
                    throw new Exception("Startup path failed: "+source);
                app.Switch(0);
                if(((FrameworkElement)win.FindName("Start")).Visibility!=Visibility.Visible)throw new Exception("Return home");
            } finally {prompt.Stop();win.Close();}
        }
        Console.WriteLine("Startup direct, Explorer open, legacy compose, plain file, ZIP-named folder, encrypted header and home PASS");
    }
    static void ExplorerCover(string root) {
        string home=Directory.CreateDirectory(Path.Combine(root,"표지 시작")).FullName;
        string file=Path.Combine(home,"압축할 문서.txt"),image=Path.Combine(home,"표지.png");
        string folder=Directory.CreateDirectory(Path.Combine(home,"폴더.zip")).FullName;
        string prefs=Path.Combine(home,"operations.txt");
        File.WriteAllText(file,"test");File.WriteAllBytes(image,RepackSample.Image("PNG"));
        new OperationDefaults{Format=1}.Save(prefs);
        foreach(string path in new[]{file,folder}) {
            var app=new App(new Vault(home),Path.Combine(home,"performance.txt"),new[]{"--explorer","cover",path});
            var win=app.Window;
            var list=(DataGrid)win.FindName("List");
            int picks=0;
            bool prepared=false;
            app.TestCoverPicker=()=>{
                picks++;
                prepared=list.Items.Count==1 && ((Entry)list.Items[0]).Source==path && app.Suffix()=="zip";
                return path==file?null:image;
            };
            try {
                win.ShowInTaskbar=false;win.ShowActivated=false;win.WindowState=WindowState.Minimized;win.Show();
                Wait(()=>picks>0);
                if(path==folder)Wait(()=>((Image)win.FindName("CoverPreview")).Source!=null);
                if(!prepared || picks!=1 || list.Items.Count!=1 || OperationDefaults.Load(prefs).Format!=1 ||
                    ((Border)win.FindName("CoverPanel")).Visibility!=(path==folder?Visibility.Visible:Visibility.Collapsed) ||
                    File.Exists(Path.ChangeExtension(file,"zip")) || File.Exists(folder+".zip"))throw new Exception("이미지 선택 또는 취소");
                if(path==folder) {
                    ((RadioButton)win.FindName("PictureExt")).IsChecked=true;
                    if(app.Suffix()!="png")throw new Exception("이미지 확장자");
                }
            } finally {win.Close();}
        }
        string archive=Path.Combine(home,"문서.7z"),target=Path.Combine(home,"문서 (이미지).png");
        Archive.Create(new[]{file},archive,1,new Job());
        var ui=new App(new Vault(home),Path.Combine(home,"performance.txt"),new[]{"--explorer","attach",archive});
        var w=ui.Window;
        int calls=0,dialogs=0;
        ui.TestCoverPicker=()=>{calls++;return image;};
        ui.TestError=message=>{throw new Exception(message);};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
        timer.Tick+=delegate {
            var dialog=w.OwnedWindows.OfType<Window>().SingleOrDefault(d=>d.IsVisible);
            if(dialog==null)return;
            timer.Stop();
            var body=(StackPanel)((ScrollViewer)dialog.Content).Content;
            var panel=(DockPanel)body.Children.OfType<Border>().Single().Child;
            var settings=panel.Children.OfType<StackPanel>().Single();
            var options=settings.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single();
            if(panel.Children.OfType<Image>().Single().Source==null || !((RadioButton)options.Children[0]).Content.ToString().Contains(".7z"))
                throw new Exception("7Z 미리보기");
            if(++dialogs==1) {
                ((RadioButton)options.Children[1]).IsChecked=true;
                Picture(body,"cover2153-attach");
                Click(body.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last());
            } else {
                if(!body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("교체")))throw new Exception("교체 안내");
                dialog.DialogResult=false;
            }
        };
        try {
            timer.Start();
            w.ShowInTaskbar=false;w.ShowActivated=false;w.Show();
            Wait(()=>File.Exists(target) && ((TextBlock)w.FindName("Heading")).Text==Path.GetFileName(target) &&
                ((Border)w.FindName("Shade")).Visibility==Visibility.Collapsed);
            timer.Start();ui.AttachCover();
            Wait(()=>dialogs==2);
            if(calls!=2 || !File.ReadAllBytes(image).Concat(File.ReadAllBytes(archive)).SequenceEqual(File.ReadAllBytes(target)))
                throw new Exception("7Z 바이트 보존");
        } finally {timer.Stop();w.Close();}
        Console.WriteLine("탐색기 이미지 선택 1회, 취소·목록·기본값 보존, 미리보기, 기존 7Z 저장·교체 안내 통과");
    }
    [STAThread] static int Main(string[] args){
        string temp=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","hive-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            ShellRegistration.OpenTestHive(temp);
            Associations.TestQuery=(ext,field)=>field==Associations.Field.FriendlyName?
                (ext=="zip"?"파일 탐색기":ext=="7z" || ext=="rar"?"다른 압축 앱":null):null;
            new Application();SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            string root=Path.Combine(Environment.CurrentDirectory,"build","ui-"+Guid.NewGuid().ToString("N"));
            var vault=new Vault(Path.Combine(root,"state"));
            var prefs=Path.Combine(root,"performance.txt");var app=new App(vault,prefs);var w=app.Window;
            w.ShowInTaskbar=false;w.ShowActivated=false;w.WindowState=WindowState.Minimized;w.Show();
            Directory.CreateDirectory(root);
            PreferencesTest(app,root);
            CheckOpen(app,root);
            StartupOpen(root);
            ExplorerCover(root);
            EditInteraction(app,root);
            RepackInteraction(app,root);
            LaunchInteraction(app,root);
            NextDialog(b=>{
                var master=(CheckBox)b.Children.OfType<Border>().First().Child;
                master.IsChecked=true;
                master.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                var options=b.Children.OfType<StackPanel>().First();
                var combo=options.Children.OfType<ComboBox>().Single();
                combo.SelectedIndex=2;combo.SelectedIndex=0;
                var names=options.Children.OfType<CheckBox>().Single();
                names.IsChecked=true;
                var actions=(Grid)((ScrollViewer)options.Children.OfType<Border>().Single().Child).Content;
                var covers=actions.Children.OfType<StackPanel>().SelectMany(c=>c.Children.OfType<CheckBox>())
                    .Where(c=>(string)c.Tag=="cover" || (string)c.Tag=="attach").ToArray();
                if(covers.Length!=2 || covers.Any(c=>c.IsChecked!=true || c.FontWeight!=FontWeights.SemiBold))
                    throw new Exception("이미지 주요 메뉴");
                foreach(var box in actions.Children.OfType<StackPanel>().SelectMany(c=>c.Children.OfType<CheckBox>()))
                    if(((string)box.Tag).StartsWith("each"))box.IsChecked=true;
                Picture(b,"explorer29");
                if(!options.IsEnabled)throw new Exception("Menu options");
            },true);
            Click((Button)w.FindName("Explorer"));
            Console.WriteLine("Explorer options UI and cancel PASS");
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
                var win=Application.Current.Windows.OfType<Window>().Single(d=>d.Owner==w);
                var view=(FrameworkElement)win.Content;
                if(!((StackPanel)view.FindName("Panel4")).IsVisible)throw new Exception("Unified settings shortcut");
                win.Close();
            }));
            Click((Button)w.FindName("Associations"));
            Console.WriteLine("Association settings preview PASS");
            if(args.Contains("--associations")) {
                w.Close();Directory.Delete(root,true);
                return 0;
            }
            NextDialog(b=>{
                var combo=b.Children.OfType<ComboBox>().Single();
                if(combo.SelectedIndex!=0)throw new Exception("Expected auto");
                combo.IsDropDownOpen=true;
                Wait(()=>combo.ItemContainerGenerator.ContainerFromIndex(0)!=null);
                var option=(ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(0);
                if(!object.Equals(option.Foreground,w.Resources["Text"]))throw new Exception("Popup colors");
                combo.IsDropDownOpen=false;
                for(int i=0;i<5;i++)combo.SelectedIndex=i;
                var fields=b.Children.OfType<Grid>().Single().Children.OfType<StackPanel>().SelectMany(x=>x.Children.OfType<TextBox>()).ToArray();
                var submit=b.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last();
                fields[0].Text="0";
                if(submit.IsEnabled)throw new Exception("Invalid thread limit accepted");
                fields[0].Text="3";fields[1].Text="64";
                var device=(TextBlock)b.Children.OfType<Border>().First().Child;
                Wait(()=>device.Text.Contains("프로그램 위치"));
                Picture(b,"performance15");
            });
            Click((Button)w.FindName("Performance"));
            if(Performance.Load(prefs).Threads!=3 || Performance.Load(prefs).MemoryMB!=64 ||
               !((TextBlock)w.FindName("PerfLabel")).Text.Contains("사용자"))throw new Exception("Save settings");
            NextDialog(b=>{b.Children.OfType<ComboBox>().Single().SelectedIndex=1;},true);
            Click((Button)w.FindName("Performance"));
            if(Performance.Load(prefs).Mode!=Speed.Custom)throw new Exception("Cancel settings");
            NextDialog(b=>{b.Children.OfType<ComboBox>().Single().SelectedIndex=0;});
            Click((Button)w.FindName("Performance"));
            Console.WriteLine("Performance UI modes, validation, save, cancel PASS");
            var progress=app.Run("압축하는 중",j=>{
                j.Meter.Describe("ZIP   ·   표준",true);
                j.Meter.Begin(new Storage{Summary="D:"},6,30,"Rust ZIP",Speed.Auto);
                j.Meter.Record(8000,20000,"자료.txt",12);
                j.Meter.Packed(8000,4000);
                if(!j.Token.WaitHandle.WaitOne(5000))throw new Exception("Cancel timeout");
                j.Token.ThrowIfCancellationRequested();
            },null,_=>{});
            var toggle=(System.Windows.Controls.Primitives.ToggleButton)w.FindName("DetailsToggle");
            Wait(()=>toggle.Visibility==Visibility.Visible);
            var peer=new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            Wait(()=>((Grid)w.FindName("ProgressDetails")).Visibility==Visibility.Visible);
            if(((TextBlock)w.FindName("Ratio")).Text!="약 50%")throw new Exception("Ratio");
            Click((Button)w.FindName("Cancel"));
            Wait(()=>progress.IsCompleted);
            if(progress.Result || ((Border)w.FindName("Shade")).Visibility!=Visibility.Collapsed)throw new Exception("Cancel UI");
            Console.WriteLine("Details toggle, ratio and cancel PASS");
            string txt=root+"\\테스트.txt";
            File.WriteAllText(txt,"UI test");
            app.Start(new[]{"--explorer","password",txt});
            var format=(ComboBox)w.FindName("Format");
            if(format.SelectedIndex!=1 || ((ComboBoxItem)format.Items[2]).IsEnabled ||
                !((TextBlock)w.FindName("PassLabel")).Text.Contains("필수"))throw new Exception("Password preset");
            app.Switch(0);
            app.Start(new[]{"--explorer","split",txt});
            if(format.SelectedIndex!=1 || ((ComboBox)w.FindName("Split")).SelectedIndex!=2 ||
                !((ComboBoxItem)format.Items[2]).IsEnabled)throw new Exception("Split preset");
            app.Switch(0);
            Archive.Create(new[]{txt},root+"\\보호.7z",1,new Job{Secret="암호"});
            var table=(DataGrid)w.FindName("List");
            var container=Path.Combine(root,"바깥.zip");
            Archive.Create(new[]{Path.Combine(root,"보호.7z")},container,1,new Job());
            app.Open(container);Wait(()=>table.Items.Count==1);
            var innerPrompt=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            innerPrompt.Tick+=delegate {
                var d=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.Owner==w);
                if(d==null)return;
                innerPrompt.Stop();
                var panel=(StackPanel)d.Content;
                panel.Children.OfType<PasswordBox>().Single().Password="암호";
                Click(panel.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Last());
            };
            innerPrompt.Start();
            app.OpenRow((Entry)table.Items[0]);
            Wait(()=>((Button)w.FindName("OuterArchive")).Visibility==Visibility.Visible);
            app.OpenRow((Entry)table.Items[0]);
            Wait(()=>((TextBox)w.FindName("DocumentText")).Text=="UI test");
            NextDialog(b=>{
                if(b.Children.OfType<TextBox>().Last().Text!="보호")throw new Exception("Wrong preview output");
            },true);
            Click((Button)w.FindName("SavePreview"));
            Click((Button)w.FindName("ExitPreview"));
            Click((Button)w.FindName("OuterArchive"));
            if(vault.Read().Items.Count!=0 || table.SelectedItem==null)throw new Exception("Nested password state");
            app.Switch(0);
            Console.WriteLine("Protected inner archive, preview, destination and return PASS");
            NextDialog(b=>{});
            Click((Button)w.FindName("Help"));
            // Surface a missing Windows profile before the modal password-save flow.
            System.Security.Cryptography.ProtectedData.Protect(new byte[]{0},null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
            app.Receive(new[]{root+"\\보호.7z"});
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
            timer.Tick+=delegate {
                if(Application.Current.Windows.OfType<Window>().Any(x=>x.Owner==w)){
                    timer.Stop();
                    NextDialog(b=>{
                        b.Children.OfType<PasswordBox>().Single().Password="암호";
                        Remember(b,"문서 보관용");
                        Picture(b,"unlock");
                    });
                }
            };
            timer.Start();
            Wait(()=>table.Items.Count==1);
            if(vault.Read().Match(VaultData.Identity(root+"\\보호.7z")).Secret!="암호")throw new Exception("7z remember");
            app.Switch(0);app.Receive(new[]{root+"\\보호.7z"});Wait(()=>table.Items.Count==1);
            table.SelectedIndex=0;
            NextDialog(b=>{
                Picture(b,"destination21");
                if(b.Children.OfType<TextBox>().Single().Text!="보호") throw new Exception("Default folder");
            },true);
            Click((Button)w.FindName("Selected"));
            Click((Button)w.FindName("Smart"));
            Wait(()=>File.Exists(root+"\\테스트 (2).txt") && ((Border)w.FindName("Shade")).Visibility==Visibility.Collapsed);
            if(File.ReadAllText(root+"\\테스트 (2).txt")!="UI test")throw new Exception("Encrypted smart");
            Console.WriteLine("Presets, help, unlock, select, destination dialog and encrypted smart extraction OK");
            File.WriteAllText(txt,"keep the original document");
            app.defaults.Conflict=DuplicateAction.Ask;
            var conflictPoll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
            conflictPoll.Tick+=delegate {
                var popup=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.Owner==w);
                if(popup==null)return;
                conflictPoll.Stop();
                var body=(StackPanel)popup.Content;
                Picture(body,"duplicate21");
                body.Children.OfType<CheckBox>().Single().IsChecked=true;
                Click(body.Children.OfType<StackPanel>().Last().Children.OfType<Button>().Single(x=>x.Content.ToString()=="덮어쓰기"));
            };
            conflictPoll.Start();
            var replaceTask=app.QuickExtract(ExtractMode.Smart);
            Wait(()=>replaceTask.IsCompleted);
            if(!replaceTask.Result || File.ReadAllText(txt)!="UI test")throw new Exception("Conflict dialog");
            var cancelConflict=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            cancelConflict.Tick+=delegate{
                var dialog=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.Owner==w);
                if(dialog==null)return;
                cancelConflict.Stop();dialog.DialogResult=false;
            };
            cancelConflict.Start();
            var cancelled=app.QuickExtract(ExtractMode.Smart);Wait(()=>cancelled.IsCompleted);
            if(cancelled.Result || File.ReadAllText(txt)!="UI test")throw new Exception("Cancel conflict");
            app.defaults.Conflict=DuplicateAction.Rename;
            Console.WriteLine("Interactive conflict, cancel and overwrite PASS");
            var zip=root+"\\업무.zip";
            Archive.Create(new[]{txt},zip,1,new Job{Secret="zip-demo-123"});
            var a=Archive.Open(zip,new Job());
            NextDialog(b=>{
                b.Children.OfType<PasswordBox>().Single().Password="incorrect";
                Remember(b,"discard");
                var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(70)};
                poll.Tick+=delegate {
                    if(!Application.Current.Windows.OfType<Window>().Any(x=>x.Owner==w))return;
                    poll.Stop();
                    NextDialog(retry=>{
                        if(vault.Read().Items.Count!=1)throw new Exception("Wrong password persisted");
                        retry.Children.OfType<PasswordBox>().Single().Password="zip-demo-123";
                        Remember(retry,"업무 자료");
                    });
                };
                poll.Start();
            });
            var task=app.Run("테스트",j=>a.Extract(root+"\\out",null,j),null,s=>{},zip,true);
            Wait(()=>task.IsCompleted);
            if(!task.Result || vault.Read().Items.Count!=2)throw new Exception("ZIP remember");
            var task2=app.Run("자동 적용",j=>a.Extract(null,null,j),null,s=>{},zip,true);
            Wait(()=>task2.IsCompleted);
            if(!task2.Result)throw new Exception("ZIP auto");
            app.Switch(0);app.Receive(new[]{zip,root+"\\보호.7z"});
            var batch=app.RunBatch();Wait(()=>batch.IsCompleted);batch.GetAwaiter().GetResult();
            if(app.queue.Count(x=>x.State==BatchState.Done)!=2)throw new Exception("Encrypted batch");
            app.Switch(0);
            Console.WriteLine("Saved password batch ZIP and 7Z PASS");
            string extra=Path.Combine(root,"다른 암호.7z");
            Archive.Create(new[]{txt},extra,1,new Job{Secret="새 비밀번호"});
            app.Receive(new[]{extra,zip});
            var pollSkip=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            bool stop=false;
            pollSkip.Tick+=delegate {
                var dialog=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.Owner==w);
                if(dialog==null)return;
                pollSkip.Stop();
                var buttons=((StackPanel)dialog.Content).Children.OfType<StackPanel>().Last();
                var button=buttons.Children.OfType<Button>().Single(x=>x.Content.ToString()==(stop?"전체 취소":"이 파일 건너뛰기"));
                var buttonPeer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)buttonPeer).Invoke();
            };
            pollSkip.Start();batch=app.RunBatch();Wait(()=>batch.IsCompleted);batch.GetAwaiter().GetResult();
            if(app.queue[0].State!=BatchState.Skipped || app.queue[1].State!=BatchState.Done)throw new Exception("Skip one");
            stop=true;
            ((ComboBox)w.FindName("BatchMode")).SelectedIndex=3;
            pollSkip.Start();batch=app.RunBatch();Wait(()=>batch.IsCompleted);batch.GetAwaiter().GetResult();
            if(app.queue[0].State!=BatchState.Cancelled || app.queue[1].State!=BatchState.Waiting)throw new Exception("Cancel all");
            app.Switch(0);
            Console.WriteLine("Password skip and stop batch PASS");
            NextDialog(b=>{
                var list=b.Children.OfType<ListBox>().Single();
                if(list.Items.Count!=2)throw new Exception("Manager");
                Picture(b,"manager");
            });
            Click((Button)w.FindName("Vault"));
            NextDialog(b=>{
                var combo=b.Children.OfType<DockPanel>().Single().Children.OfType<ComboBox>().Single();
                combo.SelectedIndex=1;
                if(b.Children.OfType<PasswordBox>().Single().Password!=((VaultItem)combo.SelectedItem).Secret)
                    throw new Exception("Selection was not applied");
            });
            var manual=Prompt.Unlock(w,vault,zip,false);
            if(manual.Selected==Guid.Empty)throw new Exception("Selection");
            app.Switch(2);
            NextDialog(b=>{});
            Click((Button)w.FindName("UseSaved"));
            if(((PasswordBox)w.FindName("Pass")).Password!="암호")throw new Exception("Compose");
            Console.WriteLine("7Z and ZIP remember, wrong password retry, auto, manager, select, compose PASS");
            NextDialog(b=>{
                var change=b.Children.OfType<StackPanel>().SelectMany(x=>x.Children.OfType<Button>()).Single(x=>x.Content.ToString()=="마스터 비밀번호 설정");
                NextDialog(dialog=>{
                    foreach(var password in dialog.Children.OfType<PasswordBox>())password.Password="only-for-test";
                });
                Click(change);
                if(!vault.HasMaster)throw new Exception("Master not configured");
            });
            Click((Button)w.FindName("Vault"));
            vault.Lock();
            if(((PasswordBox)w.FindName("Pass")).Password.Length!=0)throw new Exception("Master lock failed");
            NextDialog(b=>{
                b.Children.OfType<PasswordBox>().Single().Password="only-for-test";
                NextDialog(manager=>{
                    if(manager.Children.OfType<ListBox>().Single().Items.Count!=2)throw new Exception("Unlock");
                });
            });
            Click((Button)w.FindName("Vault"));
            Console.WriteLine("Master setup, locking and UI unlock PASS");
            w.Close(); Directory.Delete(root,true);return 0;
        } catch(Exception e) {Console.WriteLine(e);return 1;}
        finally {
            if(ShellRegistration.User!=null)ShellRegistration.User.Dispose();
            Directory.Delete(temp,true);
        }
    }
}
