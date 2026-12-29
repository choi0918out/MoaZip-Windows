using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Moa {
    internal sealed class UnpackRequest {
        internal string Target;
        internal bool Open;
        internal ExtractMode Mode;
        internal DuplicateAction Conflict;
    }
    internal partial class App {
        internal OperationDefaults defaults;
        readonly string optionsPath;
        internal OutputPlan PlanOutput(DuplicateAction conflict,HashSet<string> inputs=null) {
            var plan=new OutputPlan{Action=conflict,Inputs=inputs};
            DuplicateAction? remaining=null;
            plan.Choose=(source,target)=>remaining??Window.Dispatcher.Invoke(()=>{
                if(closing || active==null || active.IsCancellationRequested)throw new OperationCanceledException();
                bool repeat;
                var answer=Prompt.Duplicate(Window,source,target,out repeat);
                if(repeat)remaining=answer;
                return answer;
            });
            return plan;
        }
        void OpenResult(string path) {
            // Never pass an extracted file to the shell for execution.
            string directory=Directory.Exists(path)?path:Path.GetDirectoryName(path);
            try {
                Archive.CheckParents(directory);
                Process.Start(new ProcessStartInfo{FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),Arguments="\""+directory+"\"",UseShellExecute=false});
            } catch(Exception ex){Error("압축을 풀었지만 폴더를 열 수 없습니다.\n"+ex.Message);}
        }
        void CompletedExtraction(string result,OutputPlan plan,bool open,bool notify) {
            string message=plan.Summary.Length==0?"압축 풀기 완료":"압축 풀기 완료   ·   "+plan.Summary;
            Text("Status").Text=message+"    "+result;
            Text("Status").ToolTip=result;
            if(open)OpenResult(result);
            if((notify && !open) || plan.Skipped>0)
                MessageBox.Show(Window,message+"\n"+result,"모아집",MessageBoxButton.OK,MessageBoxImage.Information);
        }
    }
    internal partial class Prompt {
        internal static DuplicateAction Duplicate(Window parent,string source,string target,out bool repeat) {
            var p=new Prompt(parent,"같은 이름의 파일이 있습니다","이름 변경");
            p.win.Width=546;
            var before=new FileInfo(target);
            var after=new FileInfo(source);
            p.body.Children.Add(new TextBlock{Text=before.Name,FontWeight=FontWeights.SemiBold,FontSize=16,
                Margin=new Thickness(0,14,0,0),TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=target});
            p.body.Children.Add(new TextBlock{Text=BatchRow.ShortPath(before.DirectoryName),ToolTip=before.DirectoryName,
                Foreground=p.Tone("Muted"),Margin=new Thickness(0,4,0,14),TextTrimming=TextTrimming.CharacterEllipsis});
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());
            for(int i=0;i<2;i++){
                var info=i==0?before:after;
                var side=new StackPanel{Margin=new Thickness(14,11,14,11)};
                side.Children.Add(new TextBlock{Text=i==0?"기존 파일":"압축 파일 안의 항목",Foreground=p.Tone("Muted")});
                side.Children.Add(new TextBlock{Text=Entry.Bytes(info.Length),Margin=new Thickness(0,5,0,3),FontWeight=FontWeights.SemiBold,FontSize=16});
                side.Children.Add(new TextBlock{Text=info.LastWriteTime.ToString("yyyy-MM-dd  HH:mm:ss"),FontSize=13});
                Grid.SetColumn(side,i);grid.Children.Add(side);
            }
            p.body.Children.Add(new Border{Child=grid,Background=p.Tone("Soft"),CornerRadius=new CornerRadius(8)});
            p.Note("이름 변경을 누르면 새 파일에 번호를 붙여 둘 다 보관합니다.");
            var all=Option("이 압축 파일의 나머지 중복 파일에도 적용");
            p.body.Children.Add(all);
            DuplicateAction? answer=null;
            var skip=ActionButton("건너뛰기",delegate{answer=DuplicateAction.Skip;p.win.DialogResult=true;});
            var replace=ActionButton("덮어쓰기",delegate{answer=DuplicateAction.Replace;p.win.DialogResult=true;});
            replace.Foreground=p.Tone("Failure");
            var cancel=new Button{Content="작업 취소",IsCancel=true,Margin=new Thickness(0,0,8,0)};
            p.submit.Click+=delegate{answer=DuplicateAction.Rename;p.win.DialogResult=true;};
            var buttons=Line(cancel,replace,skip,p.submit);buttons.HorizontalAlignment=HorizontalAlignment.Right;
            buttons.Margin=new Thickness(0,22,0,0);p.body.Children.Add(buttons);
            p.win.ShowDialog();
            if(!answer.HasValue)throw new OperationCanceledException();
            repeat=all.IsChecked==true;
            return answer.Value;
        }
        internal static UnpackRequest Destination(Window parent,string file,string summary,OperationDefaults defaults) {
            var p=new Prompt(parent,"압축 풀기","풀기");
            p.win.Width=540;
            p.Note(summary);
            p.Note("저장 위치");
            var row=new DockPanel();
            var folder=new TextBox{Text=defaults.ExtractFolder??Path.GetDirectoryName(file)};
            var browse=ActionButton("찾아보기",delegate{folder.Text=Folders.Pick(p.win,folder.Text)??folder.Text;});
            browse.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(folder);p.body.Children.Add(row);
            p.Note("압축 해제 방식");
            var method=new ComboBox{ItemsSource=OperationDefaults.Methods,SelectedIndex=(int)defaults.Mode};
            p.body.Children.Add(method);
            var name=new TextBox{Text=Archive.FolderName(file),Margin=new Thickness(0,8,0,0),ToolTip="새 폴더 이름"};
            p.body.Children.Add(name);
            var hint=p.Caption("맨 위에 항목이 하나면 그대로 꺼내고, 여러 개면 새 폴더를 만듭니다.");
            p.body.Children.Add(hint);
            Action refresh=delegate {
                name.Visibility=method.SelectedIndex==0?Visibility.Visible:Visibility.Collapsed;
                hint.Visibility=method.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            };
            method.SelectionChanged+=delegate{refresh();};refresh();
            p.Note("이름이 같은 파일이 있을 때");
            var duplicates=new ComboBox{ItemsSource=OperationDefaults.Conflicts,SelectedIndex=(int)defaults.Conflict};
            p.body.Children.Add(duplicates);
            var guide=p.Caption("");
            p.body.Children.Add(guide);
            Action warn=delegate {
                guide.Text=OperationDefaults.Guides[duplicates.SelectedIndex];
                guide.Foreground=p.Tone(duplicates.SelectedIndex==2?"Failure":"Muted");
            };
            duplicates.SelectionChanged+=delegate{warn();};warn();
            var check=Option("완료 후 폴더 열기",defaults.OpenAfter(false));p.body.Children.Add(check);
            UnpackRequest result=null;
            p.Show(delegate {
                if(!Directory.Exists(folder.Text))throw new IOException("저장할 폴더를 선택해 주세요.");
                string stem=method.SelectedIndex==0?name.Text:Archive.FolderName(file);
                if(stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new IOException("새 폴더 이름을 확인해 주세요.");
                result=new UnpackRequest{Target=Archive.SafePath(folder.Text,stem),Open=check.IsChecked==true,
                    Mode=(ExtractMode)method.SelectedIndex,Conflict=(DuplicateAction)duplicates.SelectedIndex};
                return true;
            },true);
            return result;
        }
    }
}
