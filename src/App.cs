using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
using Microsoft.Win32;

[assembly: AssemblyTitle("모아집")]
[assembly: AssemblyProduct("모아집")]
[assembly: AssemblyVersion("2.16.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
namespace Moa {
    internal partial class App {
        internal readonly Window Window;
        readonly DataGrid table;
        readonly TextBox query;
        readonly List<Entry> paths=new List<Entry>();
        Archive archive;
        CoverSource cover;
        CancellationTokenSource coverLoad;
        DataGridLength originalSizeWidth,originalDateWidth;
        string secret;
        int mode; // 0 start, 1 browse, 2 compose, 3 batch
        CancellationTokenSource active;
        bool closing;
        T C<T>(string name) where T:class {return (T)Window.FindName(name);}
        TextBlock Text(string name) {return C<TextBlock>(name);}
        Button Btn(string name) {return C<Button>(name);}
        void Visible(string name,bool visible) {C<UIElement>(name).Visibility=visible?Visibility.Visible:Visibility.Collapsed;}
#if UPDATE_HTTP_TEST
        internal Action<string> TestError {get;set;}
        internal Func<string> TestCoverPicker {get;set;}
#endif
        void Error(string msg) {
#if UPDATE_HTTP_TEST
            if(TestError!=null){TestError(msg);return;}
#endif
            MessageBox.Show(Window,msg,"모아집",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        void On(string name,Action action) { Btn(name).Click+=delegate{action();}; }
        readonly Vault vault;
        Performance settings;
        readonly string prefs;
        readonly ToggleButton details;
        internal App(Vault store=null,string settingsFile=null,string[] startup=null) {
            prefs=settingsFile??Performance.DefaultPath;
            settings=Performance.Load(prefs);
            optionsPath=Path.Combine(Path.GetDirectoryName(prefs),"operations.txt");
            defaults=OperationDefaults.Load(optionsPath);
            Machine.Sample();
            vault=store??new Vault();
            var first=BeginOpen(startup);
            Window=(Window)Application.LoadComponent(new Uri("/Main.xaml",UriKind.Relative));
            InitTheme();
            table=C<DataGrid>("List"); query=C<TextBox>("Query");
            vault.Locked=delegate {secret=null;foreach(var outer in containers)outer.Password=null;C<PasswordBox>("Pass").Clear();C<PasswordBox>("Confirm").Clear();};
            Window.Closed+=delegate{vault.Dispose();};
            Text("PerfLabel").Text="성능 · "+settings.Label;
            On("Performance",ConfigurePerformance);
            var sampler=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            sampler.Tick+=delegate{if(active==null)Machine.Sample();};
            Window.Closed+=delegate{sampler.Stop();};
            sampler.Start();
            On("Vault",ManagePasswords);
            On("UseSaved",delegate{
                string value=Prompt.PickForCreation(Window,vault);
                if(value!=null){C<PasswordBox>("Pass").Password=value;C<PasswordBox>("Confirm").Password=value;}
            });
            SetupBatch();
            On("Associations",()=>OpenPreferences(4));
            On("BarUpdate",()=>{if(active==null)OpenPreferences(5);});
            On("Explorer",ConfigureExplorer);
            On("Smart",async ()=>{await QuickExtract(ExtractMode.Smart);});
            On("Home",GoHome);
            On("FirstScreen",GoHome);
            On("Open",Choose); On("StartOpen",Choose);
            On("New",()=>Switch(2)); On("StartNew",()=>Switch(2));
            On("Files",ChooseFiles);
            On("Folder",()=>{ string path=Folders.Pick(Window,null); if(path!=null) Add(new[]{path}); });
            On("Remove",Remove);
            On("PickCover",ChooseCover);
            On("RemoveCover",()=>SetCover(null));
            C<RadioButton>("PictureExt").Checked+=delegate{CoverHint();};
            C<RadioButton>("ZipExt").Checked+=delegate{CoverHint();};
            C<DockPanel>("BrowserBody").SizeChanged+=delegate(object sender,SizeChangedEventArgs e) {
                var panel=C<Border>("CoverPanel");
                panel.Height=e.NewSize.Height;
                panel.Width=Math.Min(294,Math.Max(274,e.NewSize.Width*.34));
                bool compact=e.NewSize.Height<260;
                Visible("CoverFile",!compact);
                Grid.SetRow(Btn("RemoveCover"),compact?2:0);
                Btn("RemoveCover").Margin=compact?new Thickness(0,5,0,5):new Thickness(0,0,0,6);
            };
            Window.Closed+=delegate{if(coverLoad!=null)coverLoad.Cancel();};
            On("Save",Save);
            On("CodePage",ShowEncodingMenu);
            On("Help",()=>Prompt.Help(Window));
            On("All",()=>Extract(false,false)); On("Selected",()=>Extract(true,false)); On("Test",()=>Extract(false,true));
            On("Repack",RepackArchive);
            On("Cancel",Cancel);
            details=C<ToggleButton>("DetailsToggle");
            string detailsPath=Path.ChangeExtension(prefs,"details");
            details.IsChecked=Performance.ReadDetails(detailsPath);
            details.Checked+=delegate{Visible("ProgressDetails",true);};
            details.Unchecked+=delegate{Visible("ProgressDetails",false);};
            details.Click+=delegate{
                try {Performance.WriteSetting(detailsPath,details.IsChecked==true?"1":"0");}
                catch(IOException){details.ToolTip="이 창에서만 설정이 유지됩니다.";}
                catch(UnauthorizedAccessException){details.ToolTip="이 창에서만 설정이 유지됩니다.";}
            };
            C<ComboBox>("Format").SelectionChanged+=delegate{
                int type=C<ComboBox>("Format").SelectedIndex;
                if(type>=0)C<ComboBox>("Level").SelectedIndex=defaults.LevelIndex(type);
                Options();
            };
            C<CheckBox>("Bundle").Click+=delegate{Update();};
            table.SelectionChanged+=delegate{ if(updatingSelection)return;Update(); Window.Dispatcher.BeginInvoke(new Action(Update)); };
            SetupNavigation();SetupPreview();SetupFileView();SetupDragOut();SetupArchiveBar();SetupEditing();
            Window.PreviewKeyDown+=KeyDown;
            Window.PreviewDragOver+=delegate(object s,DragEventArgs e) {
                e.Effects=DropEffect(e);
                e.Handled=true;
            };
            Window.PreviewDrop+=delegate(object s,DragEventArgs e) {
                e.Handled=true;
                e.Effects=DropEffect(e);
                if(e.Effects==DragDropEffects.Copy)ReceiveDrop((string[])e.Data.GetData(DataFormats.FileDrop),e.OriginalSource as DependencyObject);
            };
            Window.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e) {
                if(active!=null) { e.Cancel=true; closing=true; Cancel(); }
            };
            if(first!=null && first.Work.Status==TaskStatus.RanToCompletion && first.Result!=null) {
                first.Source.Dispose();
                Machine.Sample(true);
                ShowArchive(first,null);
            } else {
                Switch(0);
                if(startup!=null && startup.Length!=0)StartWhenLoaded(startup,first);
            }
        }
        void StartWhenLoaded(string[] args,Opening first) {
            RoutedEventHandler loaded=null;
            loaded=async delegate {
                Window.Loaded-=loaded;
                if(first!=null) {
                    if(!await Browse(first.File,null,false,first) || first.Result!=null)return;
                }
                Start(args);
            };
            Window.Loaded+=loaded;
        }
        void ConfigurePerformance() {
            string location=archive!=null?archive.FileName:paths.Count>0?paths[0].Source:null;
            settings=Prompt.Tune(Window,settings,prefs,location);
            Text("PerfLabel").Text="성능 · "+settings.Label;
        }
        void ManagePasswords() {
            Prompt.Manage(Window,vault);
            secret=null;
        }
        void GoHome() {
            if(active!=null || mode==0)return;
            Switch(0);
            Btn("StartOpen").Focus();
        }
        void KeyDown(object sender,KeyEventArgs e) {
            if(active!=null) { if(e.Key==Key.Escape) Cancel(); return; }
            if(dragging){e.Handled=true;return;}
            if(drawingBox){if(e.Key==Key.Escape){EndBox();table.UnselectAll();}e.Handled=true;return;}
            if(PreviewKey(e) || EditKey(e)){e.Handled=true;return;}
            if(NavigationKey(e)){e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Alt && (e.Key==Key.Home || e.SystemKey==Key.Home)){
                GoHome();e.Handled=true;return;
            }
            if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && e.Key==Key.OemComma){
                OpenPreferences();e.Handled=true;return;
            }
            if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && e.Key==Key.E){
                ConfigureExplorer();e.Handled=true;return;
            }
            if(Keyboard.Modifiers==ModifierKeys.Control) {
                if(e.Key==Key.O) Choose();
                else if(e.Key==Key.OemComma) ConfigurePerformance();
                else if(e.Key==Key.P) ManagePasswords();
                else if(e.Key==Key.B) EnterBatch();
                else if(e.Key==Key.E && mode==1 && archive.Names!=null)ShowEncodingMenu();
                else if(e.Key==Key.N) Switch(2);
                else if(e.Key==Key.F && mode==1){SearchFiles();}
                else if(e.Key==Key.S && mode==2 && paths.Count>0) Save();
                else return;
            } else if(e.Key==Key.F1) Prompt.Help(Window);
            else if(e.Key==Key.Delete && mode==3 && batchList.IsKeyboardFocusWithin) RemoveBatch();
            else if(e.Key==Key.Delete && mode==2 && table.IsKeyboardFocusWithin) Remove();
            else if(e.Key==Key.Escape && mode==1) {query.Clear();table.UnselectAll();}
            else return;
            e.Handled=true;
        }
        internal void Receive(string[] args) {
            if(args==null || args.Length==0) return;
            if(mode==3 || (mode!=2 && args.Length>1 && args.All(p=>Archive.Known(p) && File.Exists(p)))) {
                EnterBatch();AddBatch(args);return;
            }
            if(mode!=2 && args.Length==1 && File.Exists(args[0]) && (Archive.Known(args[0]) || Archive.ImageArchive(args[0]))) Open(args[0]);
            else { if(mode!=2) Switch(2); Add(args); }
        }
        void Choose() {
            var d=new OpenFileDialog{Title="압축 파일 열기",Filter=Archive.Filter,Multiselect=true};
            if(d.ShowDialog(Window)!=true)return;
            if(d.FileNames.Length==1)Open(d.FileName);
            else {EnterBatch();AddBatch(d.FileNames);}
        }
        void ChooseFiles() {
            var d=new OpenFileDialog{Title="압축할 파일 추가",Multiselect=true,Filter="모든 파일|*.*"};
            if(d.ShowDialog(Window)==true) Add(d.FileNames);
        }
        string PickCoverFile() {
#if UPDATE_HTTP_TEST
            if(TestCoverPicker!=null)return TestCoverPicker();
#endif
            var d=new OpenFileDialog{Title="압축 파일 앞에 붙일 이미지",Filter="이미지 (JPG, JPEG, PNG, WebP)|*.jpg;*.jpeg;*.png;*.webp"};
            return d.ShowDialog(Window)==true?d.FileName:null;
        }
        void ChooseCover() {
            string file=PickCoverFile();
            if(file==null)return;
            try {SetCover(new CoverSource(file));}
            catch(Exception error){Error(error.Message);}
        }
        internal async void SetCover(CoverSource source) {
            if(coverLoad!=null)coverLoad.Cancel();
            var preview=C<Image>("CoverPreview");
            var status=Text("CoverStatus");
            preview.Source=null;
            status.Text="";status.ToolTip=null;
            if(cover==null && source!=null) {
                originalSizeWidth=table.Columns[1].Width;
                originalDateWidth=table.Columns[3].Width;
                table.Columns[1].Width=new DataGridLength(86);
                table.Columns[3].Width=new DataGridLength(132);
                table.FontSize=13;
                table.Resources["CellInset"]=new Thickness(6,0,6,0);
            } else if(cover!=null && source==null) {
                table.Columns[1].Width=originalSizeWidth;
                table.Columns[3].Width=originalDateWidth;
                table.FontSize=14;
                table.Resources["CellInset"]=new Thickness(12,0,12,0);
            }
            cover=source;
            var split=C<ComboBox>("Split");
            if(cover!=null)split.SelectedIndex=0;
            split.IsEnabled=cover==null && C<ComboBox>("Format").SelectedIndex==1;
            Visible("CoverPanel",cover!=null);
            Btn("PickCover").Content=cover==null?"이미지 붙이기…":"이미지 변경…";
            Text("CoverFile").Text=cover==null?"":Path.GetFileName(cover.PathName);
            Text("CoverFile").ToolTip=cover==null?null:cover.PathName;
            C<RadioButton>("PictureExt").Content=cover==null?"이미지":"이미지 ("+cover.Extension+")";
            if(cover==null){C<RadioButton>("ZipExt").IsChecked=true;return;}
            CoverHint();
            status.Text="이미지 읽는 중…";
            using(var pending=new CancellationTokenSource()) {
                coverLoad=pending;
                try {
                    var job=new Job{Token=pending.Token};
                    var image=await Task.Run(()=>RustZip.PreviewImage(source,job),job.Token);
                    if(pending.IsCancellationRequested)return;
                    preview.Source=CoverBitmap(image);
                    status.Text="";
                } catch(Exception error) {
                    if(pending.IsCancellationRequested)return;
                    status.Text="미리보기를 표시할 수 없습니다.\n이미지를 확인해 주세요.";
                    status.ToolTip=error.Message;
                } finally {
                    if(coverLoad==pending)coverLoad=null;
                }
            }
        }
        internal static BitmapSource CoverBitmap(RustZip.Thumbnail image) {
            return BitmapSource.Create(image.Width,image.Height,96,96,PixelFormats.Bgra32,null,image.Pixels,image.Width*4);
        }
        void CoverHint() {
            string ext=C<ComboBox>("Format").SelectedIndex==1?".7z":".zip";
            C<RadioButton>("ZipExt").Content="압축 파일 ("+ext+")";
            bool picture=C<RadioButton>("PictureExt").IsChecked==true;
            Text("CoverHint").Text=picture?"안 열리면 "+ext+"로 바꿔 보세요.":"일부 앱에서는 열리지 않을 수 있습니다.";
            Text("CoverHint").ToolTip=picture?
                "다른 압축 앱에서는 확장자를 "+ext+"로 바꿔야 할 수 있습니다.":
                "이미지와 "+ext.Substring(1).ToUpperInvariant()+"을 함께 저장합니다. 일부 앱에서는 열리지 않을 수 있습니다.";
        }
        internal void Switch(int next) {
            SetCover(null);
            EndBox();
            ClosePreview(false);
            if(next!=1)containers.Clear();
            Visible("OuterArchive",next==1 && containers.Count>0);
            mode=next;
            requirePassword=false;
            Text("PassLabel").Text="비밀번호 (선택)";
            foreach(var item in C<ComboBox>("Format").Items.Cast<ComboBoxItem>())item.IsEnabled=true;
            if(mode!=1){archive=null;secret=null;rootFolder=null;}
            currentFolder=null;flatList=false;
            Visible("Navigation",mode==1);
            paths.Clear(); query.Clear();
            if(table.Items.Filter!=null)table.Items.Filter=null;
            C<PasswordBox>("Pass").Clear();C<PasswordBox>("Confirm").Clear();
            if(mode!=3)ResetBatch();
            else {outputFolder=defaults.ExtractFolder;C<ComboBox>("BatchMode").SelectedIndex=(int)defaults.Mode;}
            if(mode==2) {
                C<ComboBox>("Format").SelectedIndex=defaults.Format;
                C<ComboBox>("Level").SelectedIndex=defaults.LevelIndex(defaults.Format);
                C<ComboBox>("Split").SelectedIndex=0;
                C<CheckBox>("Bundle").IsChecked=false;
            }
            Text("VaultLabel").Text=mode==0?"비밀번호 관리":"비밀번호";
            Visible("Batch",mode==3);Visible("Associations",mode==0);
            Visible("Explorer",mode==0);Visible("Start",mode==0);Visible("Actions",mode!=0);Visible("Work",mode==1 || mode==2);
            Visible("ReadBar",mode==1);Visible("WriteBar",mode==2);Visible("Settings",mode==2);Visible("Tag",mode==1);
            table.Columns[2].Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
            table.Columns[4].Header=mode==1?"내부 경로":"원본 위치";
            Text("Heading").Text=mode==1?Path.GetFileName(archive.DisplayPath):mode==3?"일괄 풀기":"새로 압축";
            Text("Heading").ToolTip=mode==1?archive.FileName+String.Concat(containers.Reverse().Select(x=>"  ›  "+x.Child.Relative)):null;
            if(containers.Count>0)Btn("OuterArchive").ToolTip=Path.GetFileName(containers.Peek().Source.DisplayPath)+" 파일로 돌아가기  Alt+←";
            Window.Title=(mode==0?"모아집":Text("Heading").Text+"  ·  모아집");
            if(mode==1) Text("Type").Text=archive.Codec>=4?(archive.Codec==5?"TAR.ZST":"TAR.LZ4"):Volumes.First(archive.DisplayPath)?"7Z 분할":Path.GetExtension(archive.DisplayPath).TrimStart('.').ToUpperInvariant();
            EncodingLabel();
            if(mode==1) {
                currentFolder=rootFolder;
                ShowFolder();
            } else {
                table.Columns[4].Visibility=Visibility.Visible;
                table.ItemsSource=paths;
                ApplyFileLayout();
                C<StackPanel>("Crumbs").Children.Clear();
                C<StackPanel>("Crumbs").ToolTip=null;
            }
            foreach(var c in table.Columns) c.SortDirection=null;
            Options();
        }
        void Options() {
            int type=C<ComboBox>("Format").SelectedIndex;
            bool stream=type>=3;
            Visible("PickCover",mode==2 && type<2);
            if(type>=2 && cover!=null)SetCover(null);
            if(cover!=null)CoverHint();
            C<ComboBox>("Level").IsEnabled=type!=2;
            ((ComboBoxItem)C<ComboBox>("Level").Items[0]).IsEnabled=!stream;
            foreach(string name in new[]{"SplitPanel","PassPanel","ConfirmPanel","UseSaved"})Visible(name,!stream);
            Visible("StreamPanel",stream);
            Btn("UseSaved").IsEnabled=type<2;
            C<ComboBox>("Split").IsEnabled=type==1 && cover==null;
            if(type!=1) C<ComboBox>("Split").SelectedIndex=0;
            foreach(string name in new[]{"Pass","Confirm"}) {
                var field=C<PasswordBox>(name); field.IsEnabled=type<2;
                if(type>=2) field.Clear();
            }
            Update();
        }
        bool SingleStream {
            get {return paths.Count==1 && !paths[0].Folder && !paths[0].Name.EndsWith(".tar",StringComparison.OrdinalIgnoreCase);}
        }
        internal string Suffix() {
            int type=C<ComboBox>("Format").SelectedIndex;
            if(type<2 && cover!=null && C<RadioButton>("PictureExt").IsChecked==true)return cover.Extension.Substring(1);
            if(type<3)return new[]{"zip","7z","tar"}[type];
            return (SingleStream && C<CheckBox>("Bundle").IsChecked!=true?"":"tar.")+(type==3?"zst":"lz4");
        }
        void Update() {
            RefreshSide();
            Text("Status").ToolTip=null;
            if(mode==3){UpdateBatch();return;}
            if(mode==1 && appearance.Layout==2)UpdateInspector();
            int n=table.SelectedItems.Count;
            UpdateEditing(n);
            Btn("PreviewItem").IsEnabled=mode==1 && n==1 && PreviewData.Kind(table.SelectedItem as Entry)!=PreviewKind.None;
            Btn("PreviewItem").ToolTip=Btn("PreviewItem").IsEnabled?"파일 미리보기 또는 내부 압축 파일 열기  Space":
                mode==1 && n==1 && archive!=null && archive.CanLaunch(table.SelectedItem as Entry)?"더블클릭 또는 Enter로 실행 여부를 확인합니다. 저장하려면 선택 풀기를 이용하세요.":
                n==1?"미리보기를 지원하지 않는 항목입니다. 선택 풀기로 꺼낼 수 있습니다.":"사진, 텍스트 또는 압축 파일을 하나 선택하세요.";
            Btn("Selected").IsEnabled=n>0;Btn("Remove").IsEnabled=n>0;Btn("Save").IsEnabled=paths.Count>0;
            Visible("Empty",table.Items.Count==0);
            Text("Empty").Text=mode==2?"압축할 파일과 폴더를 추가하거나 여기에 끌어 놓으세요.":Searching?"검색 결과가 없습니다.":currentFolder!=null && currentFolder.Parent!=null?"빈 폴더입니다.":CanEdit?"빈 압축 파일입니다. 파일이나 폴더를 여기에 끌어 놓으세요.":"빈 압축 파일입니다.";
            if(mode==0) {
                Text("Status").Text="열기   ZIP · 7Z · RAR · TAR · ZST · LZ4 · GZ · XZ · BZ2 · CAB · ISO";
                Text("Info").Text="만들기   ZIP · 7Z · TAR · ZST · LZ4";
            } else if(mode==1 && archive!=null) {
                Btn("Smart").IsEnabled=Btn("All").IsEnabled=archive.Items.Count>0;
                Text("Status").Text=String.Format("전체 {0:N0}개    {1}{2}",archive.Items.Count,
                    Searching?"검색 "+table.Items.Count+"개    ":flatList?"":"현재 폴더 "+table.Items.Count+"개    ",n>0?n+"개 선택":"");
                Text("Info").Text=archive.Engine+"    ·    "+Entry.Bytes(archive.Length);
            } else {
                Text("Status").Text=paths.Count+"개 항목"+(n>0?"    "+n+"개 선택":"");
                int type=C<ComboBox>("Format").SelectedIndex;
                if(type>=3){
                    Visible("Bundle",SingleStream);Visible("BundleHint",!SingleStream);
                    Text("StreamHint").Text=(type==3?"용량 우선 · Zstandard":"속도 우선 · LZ4")+"   (."+Suffix()+")";
                    Text("Info").Text=Suffix().Contains(".")?"비밀번호와 분할 압축은 지원하지 않습니다.":"압축 파일 이름에 원본 확장자까지 남겨 주세요.";
                } else Text("Info").Text=new[]{"ZIP 비밀번호는 영문, 숫자, 기호 사용 가능","비밀번호를 설정하면 파일 이름도 암호화됩니다.","TAR는 압축 없이 파일을 묶습니다."}[C<ComboBox>("Format").SelectedIndex];
            }
        }
        void Add(IEnumerable<string> files) {
            foreach(string path in files){
                string full=Path.GetFullPath(path);
                if(paths.Any(x=>String.Equals(x.Source,full,StringComparison.OrdinalIgnoreCase))) continue;
                bool dir=Directory.Exists(full);
                if(!dir && !File.Exists(full)){Error("파일을 찾을 수 없습니다.\n"+full);continue;}
                if(String.IsNullOrEmpty(Path.GetFileName(full.TrimEnd('\\')))){Error("드라이브 대신 폴더를 선택해 주세요.");continue;}
                paths.Add(new Entry{Relative=full.TrimEnd('\\'),Source=full,Folder=dir,Size=dir?0:new FileInfo(full).Length,Modified=File.GetLastWriteTime(full)});
            }
            table.Items.Refresh(); Update();
        }
        void Remove(){
            foreach(Entry x in table.SelectedItems.Cast<Entry>().ToArray()) paths.Remove(x);
            table.Items.Refresh(); Update();
        }
        void Cancel(){
            if(active==null || startingProgram)return;
            if(batchRunning)stopBatch=true;
            active.Cancel(); Btn("Cancel").IsEnabled=false;Text("Pending").Text="작업 취소 중…";
        }
        PasswordChoice RequestPassword(string file,bool retry) {
            if(!retry) {
                try {
                    var match=vault.Read().Match(VaultData.Identity(file));
                    if(match!=null)return new PasswordChoice{Value=match.Secret};
                } catch(Exception) { /* A locked or unreadable vault still permits manual input. */ }
            }
            return Prompt.Unlock(Window,vault,file,retry,batchRunning?new Action(()=>stopBatch=true):null);
        }
        internal async Task<bool> Run(string caption,Action<Job> work,string password,Action<string> success,string file=null,bool needs=false,BatchRow row=null,string embeddedName=null,Opening pending=null) {
            if(active!=null) return false;
            PasswordChoice choice=null;
            while(!closing) {
                if(needs) {
                    choice=embeddedName==null?RequestPassword(file,!String.IsNullOrEmpty(password)):
                        Prompt.InnerPassword(Window,embeddedName,!String.IsNullOrEmpty(password));
                    if(choice==null){
                        if(row!=null)row.Set(stopBatch?BatchState.Cancelled:BatchState.Skipped,"비밀번호 입력을 취소했습니다.");
                        return false;
                    }
                    password=choice.Value;needs=false;
                }
                bool retry=false;
                var source=pending==null?new CancellationTokenSource():pending.Source; active=source;
                Visible("Shade",true); C<Grid>("Shell").IsEnabled=false;
                Btn("Cancel").IsEnabled=true; Text("Pending").Text=caption; Text("Detail").Text="준비 중…";
                var bar=C<ProgressBar>("Progress"); bar.IsIndeterminate=true;
                Visible("Metrics",false);Visible("DetailsToggle",false);Text("Percent").Text="";
                Text("Detail").ToolTip=null;
                Visible("ProgressDetails",details.IsChecked==true);
                var job=pending==null?new Job{Settings=settings,Secret=password,Token=source.Token,Meter=new Transfer()}:pending.Job;
                var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
                timer.Tick+=delegate {
                    if(source!=active || source.IsCancellationRequested)return;
                    var frame=job.Meter.Read();
                    if(frame!=null)ShowFrame(frame);
                };
                timer.Start();
                try {
                    StopSide();
                    await sideWork;
                    if(pending==null)source.Token.ThrowIfCancellationRequested();
                    // A password retry always starts a fresh job with the new secret.
                    var task=pending==null?Task.Run(()=>work(job)):pending.Work;
                    pending=null;
                    await task;
                } catch(NeedPassword ex) {if(file!=null || embeddedName!=null) retry=true; else {Error(ex.Message);return false;}}
                  catch(OperationCanceledException){
                      string message=job.Output.HasPublished?"작업을 취소했습니다. 이미 저장된 항목은 유지됩니다.":"작업을 취소했습니다.";
                      if(row!=null){stopBatch=true;row.Set(BatchState.Cancelled,message);}
                      else if(!closing && job.Output.HasPublished)Error(message);
                      return false;
                  }
                  catch(Exception ex){
                      if(row!=null)row.Set(BatchState.Failed,ex.Message);
                      else if(!closing)Error(ex.Message);
                      return false;
                  }
                finally {
                    timer.Stop();Machine.Sample(true);active=null;source.Dispose(); Visible("Shade",false);C<Grid>("Shell").IsEnabled=true;
                    if(!closing && mode==1)RefreshSide();
                    if(closing) Window.Close();
                }
                if(closing)return false;
                if(retry){needs=true;continue;}
                if(choice!=null && choice.Remember && job.Asked) {
                    try {choice.Commit(vault,file);}
                    catch(Exception ex){Error("작업은 완료했지만 비밀번호는 저장하지 못했습니다.\n"+ex.Message);}
                }
                success(password);return true;
            }
            return false;
        }
        // Trim leading directories first. Very long names keep the extension.
        static string FitName(TextBlock label,string full) {
            double available=label.ActualWidth>0?label.ActualWidth:496;
            var face=new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch);
            double scale=VisualTreeHelper.GetDpi(label).PixelsPerDip;
            Func<string,bool> fits=s=>new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                face,label.FontSize,label.Foreground,scale).Width<=available-6;
            string[] parts=full.Split('\\','/');
            string file=parts[parts.Length-1];
            string shown=String.Join("  ›  ",parts);
            if(fits(shown))return shown;
            if(fits(file)) {
                string best=file;
                for(int i=parts.Length-1;i>0;i--) {
                    string candidate="…  ›  "+String.Join("  ›  ",parts,i,parts.Length-i);
                    if(!fits(candidate))break;
                    best=candidate;
                }
                return best;
            }
            int[] positions=StringInfo.ParseCombiningCharacters(file);
            int low=0,high=positions.Length;
            while(low<high) {
                int mid=(low+high)/2;
                if(fits("…"+file.Substring(positions[mid])))high=mid;else low=mid+1;
            }
            return low<positions.Length?"…"+file.Substring(positions[low]):"…";
        }
        internal void ShowFrame(Frame frame) {
            Visible("Metrics",true);
            var bar=C<ProgressBar>("Progress");
            bar.IsIndeterminate=false;bar.Value=frame.Percent;
            Text("Percent").Text=frame.Percent+"%";
            Visible("DetailsToggle",true);
            var line=Text("Detail");
            if(!String.Equals(line.ToolTip as string,frame.Name,StringComparison.Ordinal)) {
                line.Text=FitName(line,frame.Name);
                line.ToolTip=frame.Name;
            }
            Text("TaskFormat").Text=frame.Format;
            Text("TaskEngine").Text=frame.Info;
            Text("TaskMode").Text=frame.Mode;
            Text("Drive").Text=frame.Storage;
            Text("Drive").ToolTip=frame.Storage;
            Text("Elapsed").Text=frame.Elapsed;
            Text("RatioLabel").Text=frame.RatioLabel;
            Text("Ratio").Text=frame.Ratio;
            Text("Rate").Text=frame.Speed;
            Text("Eta").Text=frame.Remaining;
            Text("Volume").Text=frame.Volume;
            Text("Count").Text=frame.Count;
        }
        void EncodingLabel() {
            ZipNames names=mode==1?archive.Names:null;
            Visible("EncodingBar",names!=null);
            Btn("CodePage").IsEnabled=names!=null && !names.Fixed;
            if(names==null)Text("EncodingText").Text="ZIP 파일에서만 지원합니다.";
            if(names==null)return;
            Text("EncodingText").Text=names.Title;
            Visible("EncodingArrow",!names.Fixed);
            Btn("CodePage").ToolTip=names.Fixed?"유니코드로 지정된 이름과 영문·숫자 이름은 변환할 필요가 없습니다.":
                "파일명이 깨져 보이면 다른 언어를 골라 확인하세요.  Ctrl+E";
        }
        internal ContextMenu EncodingMenu() {
            var names=archive.Names;
            var menu=new ContextMenu{Resources=Window.Resources,Style=(Style)Window.Resources["EncodingPopup"],FontFamily=Window.FontFamily,FontSize=14,PlacementTarget=Btn(Classic?"BarCodePage":"CodePage"),
                Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(int page in ZipNames.Pages) {
                string sample;
                bool shown=names.Samples.TryGetValue(page==0?names.Detected:page,out sample);
                string title=ZipNames.Label(page);
                if(page==0 && names.Detected!=0)title+=" · "+ZipNames.Label(names.Detected).Split(' ')[0];
                var header=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(2,6,8,6)};
                header.Children.Add(new TextBlock{Text=title,Width=172,FontWeight=page==names.Requested?FontWeights.Bold:FontWeights.Normal});
                if(shown)header.Children.Add(new TextBlock{
                    Text=sample.Length==0?"이 이름을 읽을 수 없음":sample,Width=265,
                    TextTrimming=TextTrimming.CharacterEllipsis,Foreground=(Brush)Window.Resources["Muted"]
                });
                var option=new MenuItem{Style=(Style)Window.Resources["EncodingEntry"],Header=header,IsChecked=page==names.Requested,Tag=page,
                    IsEnabled=!shown || sample.Length>0,ToolTip=shown && sample.Length>0?sample:null};
                int selected=page;
                option.Click+=async delegate {await ChangeEncoding(selected);};
                menu.Items.Add(option);
                if(page==0)menu.Items.Add(new Separator());
            }
            return menu;
        }
        void ShowEncodingMenu(){
            if(archive==null || archive.Names==null || archive.Names.Fixed || active!=null)return;
            EncodingMenu().IsOpen=true;
        }
        internal async Task<bool> ChangeEncoding(int page) {
            if(active!=null || archive==null || archive.Names==null || archive.Names.Fixed)return false;
            if(archive.Names.Requested==page)return true;
            Archive previous=archive, next=null;
            var selected=new HashSet<uint>(table.SelectedItems.Cast<Entry>().Select(e=>e.Id));
            ArchiveFolder index=null;
            return await Run("파일명 다시 읽는 중",job=>{
                next=Archive.Open(previous.FileName,job,page);
                if(!previous.SameFile(next))throw new IOException("압축 파일이 변경되었습니다. 다시 열어 주세요.");
                index=ArchiveFolder.Build(next,job.Token);
            },secret,value=>{
                archive=next;secret=value;
                rootFolder=index;
                currentFolder=currentFolder.Remap(index,next);
                ShowFolder();
                foreach(Entry entry in table.Items)if(selected.Contains(entry.Id))table.SelectedItems.Add(entry);
                EncodingLabel();Update();
            },previous.FileName);
        }
        internal async void Open(string file) {await OpenArchive(file);}
        Task<bool> OpenArchive(string file) {
            return Browse(file,null,false);
        }
        async void Extract(bool selected,bool test,Entry only=null) {
            var ids=only!=null?new[]{only.Id}:archive.Expand(selected?table.SelectedItems.Cast<Entry>():null);
            UnpackRequest request=null;
            string result=null;
            if(!test) {
                long total=ids.Sum(i=>Math.Max(0,archive.Items[(int)i].Size));
                string summary=ids.Length+"개 항목  ·  "+(ids.Any(i=>archive.Items[(int)i].Size<0)?"크기 미상":Entry.Bytes(total));
                if(only!=null)summary=only.Name+"   ·   "+Entry.Bytes(only.Size);
                request=Prompt.Destination(Window,archive.DisplayPath,summary,defaults);
                if(request==null)return;
            }
            string password=secret;
            bool needs=password==null && ids.Any(i=>archive.Items[(int)i].Encrypted);
            var plan=PlanOutput(test?DuplicateAction.Rename:request.Conflict);
            await Run(test?"무결성 검사 중":"압축 푸는 중",j=>{
                j.Output=plan;
                result=test?archive.Extract(null,ids,j):archive.Extract(request.Target,ids,j,request.Mode);
            },password,p=>{
                secret=p;
                if(test) {MessageBox.Show(Window,"무결성 검사를 통과했습니다.\n검사한 항목 "+ids.Length+"개","모아집",MessageBoxButton.OK,MessageBoxImage.Information);return;}
                CompletedExtraction(result,plan,request.Open,true);
            },archive.FileName,needs,null,archive.InnerName);
        }
        async void Save() {
            string pass=C<PasswordBox>("Pass").Password;
            if(requirePassword && pass.Length==0){Error("비밀번호를 입력하거나 저장한 비밀번호를 선택해 주세요.");return;}
            if(pass!=C<PasswordBox>("Confirm").Password){Error("두 비밀번호가 다릅니다.");return;}
            int type=C<ComboBox>("Format").SelectedIndex;
            string ext=Suffix();
            long split=new long[]{0,10,100,500,1900,4095}[C<ComboBox>("Split").SelectedIndex]*1024*1024;
            int level=new[]{0,1,5,9}[C<ComboBox>("Level").SelectedIndex];
            string[] src=paths.Select(x=>x.Source).ToArray();
            string stem=paths.Count==1?(paths[0].Folder?paths[0].Name:Path.GetFileNameWithoutExtension(paths[0].Name)):"새 압축 파일";
            string initial=defaults.PackFolder??Path.GetDirectoryName(src[0]);
            if(!Directory.Exists(initial)){Error("기본 저장 폴더를 찾을 수 없습니다. 설정에서 압축 위치를 변경하세요.\n"+initial);return;}
            string ending="."+ext;
            if(type>=3 && !ext.Contains("."))ending=Path.GetExtension(paths[0].Name)+ending;
            string suggestion=Path.Combine(initial,stem+ending);
            for(int i=2;File.Exists(suggestion)||Directory.Exists(suggestion);i++)
                suggestion=Path.Combine(initial,stem+" ("+i+")"+ending);
            var d=new SaveFileDialog{Title="새 압축 파일 저장",FileName=Path.GetFileName(suggestion),InitialDirectory=initial,AddExtension=true,
                DefaultExt="."+ext,Filter=ext.ToUpperInvariant()+" 파일|*."+ext,OverwritePrompt=false};
            if(d.ShowDialog(Window)!=true)return;
            if(!d.FileName.EndsWith("."+ext,StringComparison.OrdinalIgnoreCase)){Error("파일 확장자는 ."+ext+"로 지정해 주세요.");return;}
            if(type>=3 && (Archive.StreamType(d.FileName)>=4)!=ext.Contains(".")){
                Error("TAR로 묶으려면 해당 옵션을 선택해 주세요.");return;
            }
            if(File.Exists(d.FileName)){Error("같은 이름의 파일이 있습니다. 다른 이름을 선택해 주세요.");return;}
            var picture=cover;
            string target=d.FileName;
            var stages=new[]{type==1?"7Z 압축 중":"ZIP 압축 중","이미지 붙이는 중","이미지와 압축 파일 검사 중","저장 중"};
            bool done=await Run(picture==null?"압축하는 중":"이미지와 원본 확인 중",j=>{
                if(picture==null)Archive.Create(src,target,level,j,split);
                else Archive.CreateCovered(src,target,level,j,picture,n=>Window.Dispatcher.Invoke(new Action(()=>{
                    if(!j.Token.IsCancellationRequested)Text("Pending").Text=stages[n-1];
                })),type==1);
            },pass,p=>{});
            if(!done)return;
            await Browse(target+(split>0?".001":""),pass,true);
        }
        // Only plain open requests can bypass the home screen. Keep every other
        // Explorer verb on Start's existing validation and action path.
        internal sealed class Opening {
            internal readonly string File;
            internal Archive Result;
            internal ArchiveFolder Index;
            internal CancellationTokenSource Source;
            internal Job Job;
            internal Task Work;
            internal Opening(string file){File=file;}
            internal void Read(Job job) {
                Result=Archive.Open(File,job);
                Index=ArchiveFolder.Build(Result,job.Token);
            }
        }
        Opening BeginOpen(string[] args) {
            if(args==null)return null;
            string path;
            if(args.Length==1)path=args[0];
            else if(args.Length==3 && args[0]=="--explorer" && (args[1]=="open" || args[1]=="compose"))path=args[2];
            else return null;
            try { path=Path.GetFullPath(path); }
            catch(ArgumentException){return null;}
            catch(NotSupportedException){return null;}
            catch(IOException){return null;}
            if(!Archive.Known(path))return null;
            var first=new Opening(path){Source=new CancellationTokenSource()};
            first.Job=new Job{Settings=settings,Token=first.Source.Token,Meter=new Transfer()};
            first.Work=Task.Run(()=>{
                // Directories and missing files must still pass through Start.
                if(File.Exists(path))first.Read(first.Job);
            });
            return first;
        }
        void ShowArchive(Opening opened,string password) {
            containers.Clear();archive=opened.Result;rootFolder=opened.Index;
            secret=String.IsNullOrEmpty(password)?null:password;
            Switch(1);
        }
        Task<bool> Browse(string file,string password,bool created,Opening pending=null) {
            var opened=pending??new Opening(file);
            return Run(created?"저장한 압축 파일 여는 중":"압축 파일 여는 중",opened.Read,password,p=>{
                if(opened.Result==null)return;
                ShowArchive(opened,p);
                if(created)Text("Status").Text="압축 완료    "+archive.FileName;
            },created?null:file,pending:pending);
        }
        [STAThread] public static void Main(string[] args) {
#if MOAZIP_RELEASE
            if(args.Length==1 && args[0]==UpdateHelper.ApplyArg){UpdateHelper.Run();return;}
            bool restarted=args.Length==1 && args[0]==UpdateHelper.RestartArg;
            if(restarted)args=new string[0];
#endif
            // Resolve the UI font while the main thread loads markup. Only WPF's
            // process-wide font cache is shared. All controls stay on the STA.
            Task.Run(delegate {
                try {
                    GlyphTypeface face;
                    new Typeface("Malgun Gothic").TryGetGlyphTypeface(out face);
                } catch(Exception) { /* Optional. Normal WPF fallback remains available. */ }
            });
            var application=new Application();
            application.DispatcherUnhandledException+=delegate(object s,System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e){
                MessageBox.Show(e.Exception.GetBaseException().Message,"모아집",MessageBoxButton.OK,MessageBoxImage.Error);e.Handled=true;
            };
            try {
                var app=new App(startup:args);
#if MOAZIP_RELEASE
                if(restarted)app.Window.ContentRendered+=delegate{UpdateHelper.Complete();};
                else if(args.Length==0 || (args.Length==1 && Archive.Known(args[0])) ||
                    (args.Length==3 && args[0]=="--explorer" && args[1]=="open"))app.Window.ContentRendered+=app.AutoCheck;
#endif
                application.Run(app.Window);
            } catch(Exception e) { MessageBox.Show(e.GetBaseException().Message,"모아집"); }
        }
    }
}
