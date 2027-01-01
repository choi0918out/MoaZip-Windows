using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Moa {
    // Use the Windows folder picker without importing shell extensions or registering COM components.
    internal static class Folders {
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Item {
            void Bind(); void Parent();
            void GetDisplayName(uint format,[MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
        [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Dialog {
            [PreserveSig] int Show(IntPtr owner);
            void Types(); void TypeIndex(); void GetTypeIndex(); void Advise(); void Unadvise();
            void SetOptions(uint flags); void GetOptions(out uint flags); void DefaultFolder();
            void SetFolder(Item folder); void GetFolder(); void Selection(); void File(); void GetName();
            void Title([MarshalAs(UnmanagedType.LPWStr)]string title); void Ok(); void Label();
            void Result(out Item item);
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
        static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out Item item);
        public static string Pick(Window owner,string initial,string title="폴더 선택") {
            Dialog dlg=(Dialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
            Item result=null,dir=null;
            try {
                uint flags; dlg.GetOptions(out flags);
                dlg.SetOptions(flags|0x20|0x40|0x800);
                dlg.Title(title);
                if(Directory.Exists(initial)) {
                    Guid id=typeof(Item).GUID;
                    SHCreateItemFromParsingName(initial,IntPtr.Zero,ref id,out dir); dlg.SetFolder(dir);
                }
                int hr=dlg.Show(new WindowInteropHelper(owner).Handle);
                if(hr==unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(hr);
                dlg.Result(out result); string path;
                result.GetDisplayName(0x80058000,out path);
                return path;
            } finally {
                if(result!=null) Marshal.ReleaseComObject(result);
                if(dir!=null) Marshal.ReleaseComObject(dir);
                Marshal.ReleaseComObject(dlg);
            }
        }
    }
    internal partial class Prompt {
        readonly Window win;
        readonly StackPanel body=new StackPanel{Margin=new Thickness(24,20,24,24)};
        readonly Button submit;
        Brush Tone(string key) {return (Brush)win.Resources[key];}
        public Prompt(Window parent,string heading,string ok) {
            win=new Window{Owner=parent,Title="모아집",Width=488,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=body,Resources=parent.Resources,FontFamily=parent.FontFamily,FontSize=14,
                Foreground=parent.Foreground,ShowInTaskbar=false,Background=parent.Background};
            Theme.Attach(win);
            body.Children.Add(new TextBlock{Text=heading,FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,0,4)});
            submit=new Button{Content=ok,Style=(Style)parent.Resources["Primary"],MinWidth=98,IsDefault=true};
        }
        void Note(string msg) {
            body.Children.Add(new TextBlock{Text=msg,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,6),Foreground=Tone("Muted"),LineHeight=22});
        }
        bool Show(Func<bool> validate,bool cancel,Action cancelAll=null) {
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,22,0,0)};
            if(cancelAll!=null)buttons.Children.Add(ActionButton("전체 취소",delegate{cancelAll();win.DialogResult=false;}));
            if(cancel) buttons.Children.Add(new Button{Content=cancelAll==null?"취소":"이 파일 건너뛰기",MinWidth=80,IsCancel=true,Margin=new Thickness(0,0,8,0)});
            submit.Click+=delegate { try{if(validate==null || validate()) win.DialogResult=true;}
                catch(Exception ex){MessageBox.Show(win,ex.Message,"모아집",MessageBoxButton.OK,MessageBoxImage.Warning);} };
            buttons.Children.Add(submit); body.Children.Add(buttons);
            return win.ShowDialog()==true;
        }
        internal static Performance Tune(Window parent,Performance current,string path,string location) {
            var p=new Prompt(parent,"성능 설정","저장");
            var machine=Machine.Read();
            var device=new TextBlock{Text=machine.Summary,LineHeight=24,TextWrapping=TextWrapping.Wrap,
                Foreground=p.Tone("AccentText"),FontWeight=FontWeights.SemiBold};
            p.body.Children.Add(new Border{Child=device,Margin=new Thickness(0,12,0,4),Padding=new Thickness(14,10,14,10),
                Background=p.Tone("Soft"),CornerRadius=new CornerRadius(8)});
            var directory=location==null?AppDomain.CurrentDomain.BaseDirectory:Path.GetDirectoryName(Path.GetFullPath(location));
            string title=location==null?"프로그램 위치":"원본 위치";
            p.win.Loaded+=async delegate {
                var kind=await System.Threading.Tasks.Task.Run(()=>new Storage().Detect(directory));
                device.Text+="\n"+title+"   "+Path.GetPathRoot(directory)+"   ·   "+Storage.Label(kind);
            };
            p.Note("성능 모드");
            var modes=new ComboBox{ItemsSource=Performance.Labels,SelectedIndex=(int)current.Mode};
            p.body.Children.Add(modes);
            var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,LineHeight=22,Margin=new Thickness(0,10,0,6)};
            p.body.Children.Add(hint);
            var custom=new Grid{Margin=new Thickness(0,8,0,6)};
            custom.ColumnDefinitions.Add(new ColumnDefinition());custom.ColumnDefinitions.Add(new ColumnDefinition());
            var fields=new[]{new TextBox{Text=current.Threads.ToString()},new TextBox{Text=current.MemoryMB.ToString()}};
            for(int i=0;i<2;i++){
                var column=new StackPanel{Margin=i==0?new Thickness(0,0,8,0):new Thickness(8,0,0,0)};
                column.Children.Add(new TextBlock{Text=i==0?"최대 스레드 수 (1~64)":"병렬 처리 예산 (8~512 MB)",Margin=new Thickness(0,0,0,6)});
                column.Children.Add(fields[i]);Grid.SetColumn(column,i);custom.Children.Add(column);
            }
            p.body.Children.Add(custom);
            var estimate=new TextBlock{FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,0)};
            p.body.Children.Add(estimate);
            p.Note("일반 ZIP의 압축·풀기·검사에 적용됩니다. 메모리 예산은 병렬 작업용이며 앱 전체 사용량은 달라질 수 있습니다.");
            p.Note("암호 ZIP과 7Z는 압축할 때만 스레드 설정을 반영합니다. 풀기는 엔진이 관리합니다.");
            var descriptions=new[]{
                "CPU와 여유 메모리, 파일 수에 맞춰 조절합니다. 원본과 저장 위치 중 느린 장치에 맞춰 동시 작업 수를 제한합니다.",
                "최대 2개 스레드를 사용해 다른 앱이 쓸 자원을 남겨 둡니다.",
                "사용 가능한 CPU 스레드의 약 절반을 사용합니다.",
                "여유 메모리와 파일 수가 허용하는 범위에서 모든 CPU 스레드를 활용합니다.",
                "사용 가능한 CPU와 여유 메모리 범위에서 지정한 한도를 적용합니다."};
            Performance next=null;
            Action update=delegate {
                var mode=(Speed)modes.SelectedIndex;
                hint.Text=descriptions[(int)mode];
                custom.Visibility=mode==Speed.Custom?Visibility.Visible:Visibility.Collapsed;
                int t=current.Threads,b=current.MemoryMB;
                if(mode==Speed.Custom && (!int.TryParse(fields[0].Text,out t) || t<1 || t>64 ||
                    !int.TryParse(fields[1].Text,out b) || b<8 || b>512)) {
                    p.submit.IsEnabled=false;estimate.Text="표시된 범위 안의 정수를 입력하세요.";return;
                }
                p.submit.IsEnabled=true;
                next=new Performance{Mode=mode,Threads=t,MemoryMB=b};
                var pack=next.Choose(machine,64,false);var unpack=next.Choose(machine,64,true);
                estimate.Text=String.Format("CPU·메모리 기준   압축 {0}개  ·  풀기 {1}개  ·  {2} MB",pack.Threads,unpack.Threads,pack.MemoryMB);
            };
            modes.SelectionChanged+=delegate{update();};
            foreach(var field in fields)field.TextChanged+=delegate{update();};
            update();
            return p.Show(delegate{next.Save(path);return true;},true)?next:current;
        }
        public static void Help(Window parent) {
            var p=new Prompt(parent,"모아집   2.14.2","닫기");
            p.Note("Alt + Home    처음 화면으로 돌아가기\nCtrl + Shift + ,    화면·파일 목록·압축 설정\nCtrl + Shift + E    탐색기 연동 설정\nCtrl + O    압축 파일 열기\nCtrl + B    일괄 작업 (각각 압축·풀기·검사)\nCtrl + N    새로 압축하기\nCtrl + ,    성능 설정\nCtrl + P    비밀번호 관리\nCtrl + E    ZIP 파일명 인코딩 선택\nCtrl + F    압축 파일 안에서 검색\nCtrl + A    목록 전체 선택\nInsert / Ctrl + Insert    파일 / 폴더 추가 (일반 ZIP·7Z)\nDelete      압축 파일에서 삭제 또는 새 압축 목록에서 빼기");
            p.Note("더블클릭 또는 Enter로 폴더를 열고, Alt + ↑ 또는 목록에서 Backspace로 상위 폴더로 이동합니다. 검색 결과에서 Ctrl + Enter로 원래 위치를 찾습니다.");
            p.Note("사진, 텍스트, 내부 압축 파일은 더블클릭으로 미리 봅니다. Esc로 목록에, Alt + ←로 바깥 압축 파일에 돌아갑니다. 일반 압축 파일의 EXE는 더블클릭 또는 Enter 후 실행을 선택해야 시작합니다. 그 밖의 형식은 저장 위치를 묻습니다.");
            p.Note("설정 → 기본 앱 설정에서 압축 파일 연결을 시작합니다. 파일 목록에서 탐색기형과 Windows 아이콘을 선택할 수 있습니다.");
            p.Note("목록 빈 곳에서 드래그하거나 선택하지 않은 행부터 위아래로 쓸어 여러 항목을 고르세요. 선택한 파일을 탐색기나 바탕 화면에 놓으면 그 위치에 바로 풉니다. 위치가 불분명하면 폴더를 묻습니다.");
            p.Note("ZIP과 7Z는 AES-256 암호화를 지원합니다. 7Z는 파일 이름도 숨깁니다. 분할한 7Z는 조각을 한 폴더에 모은 뒤 .001 파일을 여세요. TAR는 압축 없이 파일을 묶습니다. RAR는 새로 만들 수 없습니다.");
            p.Note("다시 압축은 ZIP·7Z·RAR·TAR의 전체 내용을 새 7Z 또는 ZIP에 저장합니다. 암호화·분할·내부 압축 파일은 제외됩니다. 원본은 그대로 남습니다.");
            p.Note("작업 창에서 처리 속도와 남은 시간, 저장장치 종류를 확인할 수 있습니다. 자동 모드는 저장장치에 따라 스레드 수를 조절합니다.");
            p.Note("ZIP은 호환성, Zstandard는 용량, LZ4는 속도를 고려할 때 권장합니다. Zstandard와 LZ4는 단일 파일을 압축하거나 여러 항목을 TAR로 묶습니다. 비밀번호와 분할은 지원하지 않습니다.");
            p.Note("7-Zip 26.06  © Igor Pavlov\nGNU LGPL 2.1 이상 · BSD · unRAR 제한 조건\n라이선스와 엔진 소스는 함께 제공된 licenses 폴더에서 확인할 수 있습니다.");
            if(SystemParameters.WorkArea.Height<1080) {
                p.win.Content=null;
                p.win.Content=new ScrollViewer{Content=p.body,MaxHeight=Math.Max(280,SystemParameters.WorkArea.Height-76),
                    VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            }
            p.Show(null,false);
        }
    }
}
