using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Linq;
using System.Threading;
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
        if(app.appearance.Mode!=ColorMode.System || File.Exists(file) || ((DataGrid)w.FindName("List")).RowHeight!=38)throw new Exception("Cancel theme");
        show(view=>{
            ((RadioButton)((Panel)view.FindName("Themes")).Children[2]).IsChecked=true;
            ((TextBox)view.FindName("Hex")).Text="#3986DE";
            Click((Button)view.FindName("SaveTheme"));
        });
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
            Picture(view,"defaults25");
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
    }
    [STAThread] static int Main(){
        try {
            new Application();SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            string root=Path.Combine(Environment.CurrentDirectory,"build","ui-"+Guid.NewGuid().ToString("N"));
            var vault=new Vault(Path.Combine(root,"state"));
            var prefs=Path.Combine(root,"performance.txt");var app=new App(vault,prefs);var w=app.Window;
            w.ShowInTaskbar=false;w.ShowActivated=false;w.WindowState=WindowState.Minimized;w.Show();
            Directory.CreateDirectory(root);
            PreferencesTest(app,root);
            EditInteraction(app,root);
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
                foreach(var box in actions.Children.OfType<StackPanel>().SelectMany(c=>c.Children.OfType<CheckBox>()))
                    if(((string)box.Tag).StartsWith("each"))box.IsChecked=true;
                Picture(b,"explorer29");
                if(!options.IsEnabled)throw new Exception("Menu options");
            },true);
            Click((Button)w.FindName("Explorer"));
            Console.WriteLine("Explorer options UI and cancel PASS");
            NextDialog(b=>{Picture(b,"connections19");});
            Click((Button)w.FindName("Associations"));
            Console.WriteLine("Association settings preview PASS");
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
    }
}
