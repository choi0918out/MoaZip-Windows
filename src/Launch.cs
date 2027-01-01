using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Moa {
    internal partial class App {
        static readonly ConcurrentDictionary<string,byte> runningPrograms=new ConcurrentDictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        bool confirmingProgram,startingProgram;
        static Action StartProgram(ProcessStartInfo info) {
            var child=Process.Start(info);
            if(child==null)throw new IOException("실행한 프로그램을 확인할 수 없습니다.");
            return delegate {using(child)child.WaitForExit();};
        }
#if !MOAZIP_RELEASE
        internal Func<ProcessStartInfo,Action> ProgramStarter=StartProgram;
#endif
        static void ForgetProgram(string key) {
            byte unused;
            runningPrograms.TryRemove(key,out unused);
        }
        // The worker owns the file until the shell accepts it. Once started, a
        // foreground waiter handles cleanup even if the user closes the window.
        void StartAndWatch(TemporaryProgram program,string key,Job job) {
            Window.Dispatcher.Invoke(new Action(delegate {
                job.Token.ThrowIfCancellationRequested();
                if(closing || !Window.IsVisible)throw new OperationCanceledException();
                startingProgram=true;
                Btn("Cancel").IsEnabled=false;
                Text("Pending").Text="Windows에서 실행 확인 중";
            }));
            var info=new ProcessStartInfo {UseShellExecute=true,FileName=program.FileName,WorkingDirectory=Path.GetDirectoryName(program.FileName)};
            Action wait;
            try {
#if MOAZIP_RELEASE
                wait=StartProgram(info);
#else
                wait=ProgramStarter(info);
#endif
            } catch(Win32Exception error) {
                if(error.NativeErrorCode==1223)throw new OperationCanceledException();
                throw new IOException("프로그램을 시작하지 못했습니다.\n"+error.Message);
            }
            if(wait==null)throw new IOException("프로그램을 시작하지 못했습니다.");
            program.ReleaseFiles();
            var thread=new Thread(new ThreadStart(delegate {
                try {wait();}
                catch(Win32Exception) {}
                catch(InvalidOperationException) {}
                finally {program.Dispose();ForgetProgram(key);}
            })){Name="모아집 임시 실행 파일 정리"};
            thread.Start();
        }
        async void LaunchExecutable(Entry item) {
            if(confirmingProgram || closing || previewItem!=null || active!=null)return;
            var source=archive;
            string key=source.FileName+"|"+item.Relative;
            if(!runningPrograms.TryAdd(key,0)) {
                Text("Status").Text="이미 실행 중인 파일입니다.";
                return;
            }
            bool started=false;
            try {
                long total=source.CheckLaunch(item);
                confirmingProgram=true;
                if(!Prompt.RunProgram(Window,source,item,total) || closing || archive!=source || !Window.IsVisible)return;
                confirmingProgram=false;
                await Run("실행 준비를 위해 전체 압축 푸는 중",job=>{
                    var program=source.PrepareProgram(item,job);
                    try {
                        StartAndWatch(program,key,job);
                        started=true;
                    } finally {if(!started)program.Dispose();}
                },secret,p=>{secret=p;Text("Status").Text="실행을 요청했습니다.    "+item.Name;},
                    source.FileName,secret==null && source.Items.Any(e=>e.Encrypted));
            } catch(Exception e) {if(!closing)Error(e.Message);}
            finally {
                confirmingProgram=false;startingProgram=false;
                if(!started)ForgetProgram(key);
            }
        }
    }

    internal partial class Prompt {
        internal static bool RunProgram(Window owner,Archive source,Entry item,long total) {
            var p=new Prompt(owner,"프로그램을 실행할까요?","실행");
            p.win.Width=520;
            p.submit.IsDefault=false;
            p.body.Children.Add(new TextBlock{Text=item.Name,FontSize=17,FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(0,12,0,0),TextWrapping=TextWrapping.Wrap});
            p.Note("압축 파일    "+source.FileName+"\n내부 경로    "+item.Relative+"\n실행 파일    "+Entry.Bytes(item.Size)+
                "\n전체 풀기    "+Entry.Bytes(total)+"    ·    임시 드라이브 여유 공간    "+Entry.Bytes(Archive.LaunchSpace()));
            p.body.Children.Add(new Border{Background=p.Tone("Soft"),Padding=new Thickness(14,11,14,11),
                Margin=new Thickness(0,10,0,0),CornerRadius=new CornerRadius(8),
                Child=new TextBlock{Text="EXE와 함께 불러오는 DLL도 PC의 파일이나 설정을 변경할 수 있습니다. 압축 파일 전체의 출처를 신뢰할 때만 실행하세요.",
                    LineHeight=23,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Foreground=p.Tone("AccentText")}});
            p.Note("DLL과 데이터 등 모든 항목을 새 임시 폴더에 원래 구조대로 풀고, 선택한 EXE만 해당 폴더에서 실행합니다. 종료 후 변경되지 않은 임시 파일은 정리합니다.");
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
            var cancel=new Button{Content="취소",IsCancel=true,IsDefault=true,MinWidth=98,Margin=new Thickness(0,0,8,0)};
            cancel.Click+=delegate{p.win.DialogResult=false;};
            p.submit.Click+=delegate{p.win.DialogResult=true;};
            buttons.Children.Add(cancel);buttons.Children.Add(p.submit);p.body.Children.Add(buttons);
            p.win.Loaded+=delegate{cancel.Focus();};
            p.win.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e) {
                if(e.IsRepeat && e.Key==System.Windows.Input.Key.Enter)e.Handled=true;
            };
            p.win.Content=null;
            p.win.Content=new ScrollViewer{Content=p.body,MaxHeight=Math.Max(240,SystemParameters.WorkArea.Height-80),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            return p.win.ShowDialog()==true;
        }
    }
}
