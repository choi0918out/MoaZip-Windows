using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using Microsoft.Win32;

[assembly: AssemblyProduct("모아집")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
namespace Moa {
    internal sealed class SetupWindow : Window {
        readonly Setup setup;
        readonly bool remove;
        readonly CheckBox desktop;
        readonly Button primary,secondary;
        readonly TextBlock status;
        readonly ProgressBar progress;
        CancellationTokenSource running;
        bool done;
        static SolidColorBrush Brush(string color){return (SolidColorBrush)new BrushConverter().ConvertFromString(color);}
        static TextBlock Label(string text,int size,string color) {
            return new TextBlock{Text=text,FontSize=size,Foreground=Brush(color),TextWrapping=TextWrapping.Wrap};
        }
        static Button ActionButton(string text,bool accent) {
            var button=new Button{Content=text,MinWidth=98,Height=36,FontWeight=FontWeights.SemiBold,
                Foreground=accent?Brush("#FFFFFF"):Brush("#223346"),Background=Brush(accent?"#00776D":"#EDF1F6"),
                BorderThickness=new Thickness(0),Margin=new Thickness(10,0,0,0),Cursor=System.Windows.Input.Cursors.Hand};
            var box=new FrameworkElementFactory(typeof(Border));
            box.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
            box.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Button.BackgroundProperty));
            var content=new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            box.AppendChild(content);
            var template=new ControlTemplate(typeof(Button)){VisualTree=box};
            foreach(var property in new[]{IsMouseOverProperty,IsEnabledProperty}) {
                var trigger=new Trigger{Property=property,Value=property==IsMouseOverProperty};
                trigger.Setters.Add(new Setter(OpacityProperty,property==IsMouseOverProperty?0.86:0.55));
                template.Triggers.Add(trigger);
            }
            button.Template=template;
            return button;
        }
        internal SetupWindow(Setup setup,bool remove) {
            this.setup=setup;this.remove=remove;
            Title=remove?"모아집 제거":"모아집 설치";
            Width=530;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.CanMinimize;
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            Background=Brush("#FFFFFF");FontFamily=new FontFamily("Malgun Gothic");FontSize=14;
            UseLayoutRounding=true;
            var panel=new StackPanel{Margin=new Thickness(30,26,30,24)};
            Content=panel;
            var top=new DockPanel();
            using(var icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location)) {
                Icon=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                top.Children.Add(new Image{Source=Icon,Width=48,Height=48,Margin=new Thickness(0,0,14,0)});
            }
            var title=new StackPanel();
            var header=Label(Title,23,"#172C40");header.FontWeight=FontWeights.Bold;
            title.Children.Add(header);
            title.Children.Add(Label(remove?"현재 사용자":Release.Current.ToString(3)+"   ·   Windows x64   ·   현재 사용자",13,"#52687A"));
            top.Children.Add(title);panel.Children.Add(top);
            var description=Label(remove?"설치된 앱과 모아집이 만든 바로가기를 제거합니다.\n개인 설정과 저장한 비밀번호는 그대로 남습니다.":
                "시작 메뉴에 모아집을 추가합니다. 관리자 권한은 필요 없습니다.\n파일 연결과 탐색기 메뉴는 설치 후 설정에서 선택하세요.",14,"#243749");
            description.LineHeight=23;description.Margin=new Thickness(0,22,0,16);
            panel.Children.Add(description);
            var location=Label(setup.App,13,"#364D61");
            panel.Children.Add(new Border{Background=Brush("#F1F5F8"),CornerRadius=new CornerRadius(7),
                Padding=new Thickness(12,11,12,11),Child=location});
            desktop=new CheckBox{Content="바탕 화면에 바로가기 만들기",IsChecked=setup.Desktop,
                Margin=new Thickness(1,18,0,0),VerticalContentAlignment=VerticalAlignment.Center,Foreground=Brush("#243749")};
            if(!remove)panel.Children.Add(desktop);
            status=Label("진행하기 전에 실행 중인 모아집을 닫아 주세요.",13,"#52687A");
            status.Margin=new Thickness(0,18,0,12);panel.Children.Add(status);
            progress=new ProgressBar{Height=3,Visibility=Visibility.Hidden,Foreground=Brush("#00776D")};
            panel.Children.Add(progress);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
            primary=ActionButton(remove?"제거":setup.Installed?"다시 설치":"설치",true);
            secondary=ActionButton("취소",false);
            secondary.Click+=(s,e)=>Close();
            primary.Click+=Run;
            buttons.Children.Add(secondary);buttons.Children.Add(primary);panel.Children.Add(buttons);
            Closing+=(s,e)=>{if(running!=null){running.Cancel();e.Cancel=true;}};
            PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape)Close();};
        }
        async void Run(object sender,RoutedEventArgs args) {
            if(done) {
                if(!remove)try {
                    Process.Start(new ProcessStartInfo(setup.Exe){UseShellExecute=false,WorkingDirectory=setup.App});
                } catch(Exception ex){MessageBox.Show(this,ex.Message,Title);return;}
                Close();return;
            }
            bool link=desktop.IsChecked==true;
            running=new CancellationTokenSource();
            desktop.IsEnabled=primary.IsEnabled=false;
            progress.Visibility=Visibility.Visible;progress.IsIndeterminate=true;
            status.Text=remove?"설치된 파일을 확인하고 있습니다.":"설치 파일을 확인하고 있습니다.";
            try {
                string result=await Task.Run(()=>setup.Apply(Assembly.GetExecutingAssembly(),remove,link,running.Token));
                done=true;
                status.Foreground=Brush("#006E61");
                status.Text=(remove?"모아집을 제거했습니다.":"모아집을 설치했습니다.")+(result==""?"":"\n"+result);
                primary.Content=remove?"닫기":"모아집 실행";
                if(remove)secondary.Visibility=Visibility.Collapsed;
                secondary.Content="닫기";
            } catch(OperationCanceledException){status.Text="취소했습니다.";desktop.IsEnabled=true;}
              catch(Exception ex){status.Text="작업을 마치지 못했습니다.\n"+ex.Message;status.Foreground=Brush("#A82B32");desktop.IsEnabled=true;}
            finally {
                running.Dispose();running=null;
                progress.IsIndeterminate=false;progress.Visibility=Visibility.Hidden;
                primary.IsEnabled=true;
            }
        }
#if !SETUP_TEST
        [STAThread] static int Main(string[] args) {
            if(args.Length!=0)return 1;
            try {
                Environment.CurrentDirectory=Environment.SystemDirectory;
                var setup=new Setup(Registry.CurrentUser,InstallRecord.Home,
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp"));
#if UNINSTALL
                if(!String.Equals(Assembly.GetExecutingAssembly().Location,Path.Combine(InstallRecord.Home,"Uninstall.exe"),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Windows 설정의 설치된 앱 목록에서 제거하세요.");
                var window=new SetupWindow(setup,true);
#else
                var window=new SetupWindow(setup,false);
#endif
                window.ShowDialog();
                return window.done?0:1;
            } catch(Exception ex){MessageBox.Show(ex.Message,"모아집");return 1;}
        }
#endif
    }
}
