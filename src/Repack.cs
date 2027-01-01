using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Moa {
    internal sealed class RepackRequest {
        internal string Target;
        internal int Level;
        internal bool KeepImage;
        internal static string Change(long before,long after) {
            long delta=Math.Abs(after-before);
            if(delta==0)return "크기 변화 없음";
            double percent=100.0*delta/before;
            string ratio=percent<0.05?"0.1% 미만":percent.ToString("0.#")+"%";
            return Entry.Bytes(delta)+(after<before?" 절감":" 증가")+"   ("+ratio+")";
        }
    }
    internal partial class App {
        async void RepackArchive() {
            if(mode!=1 || previewItem!=null || archive==null || active!=null || closing)return;
            Archive source=archive;
            RepackRequest request;
            RepackLayout layout=null;
            try {
                if(!await Run("원본 형식 확인 중",job=>layout=source.InspectRepack(job),null,p=>{}))return;
                if(closing || source!=archive)return;
                request=Prompt.Repack(Window,source,layout);
            } catch(Exception e){Error(e.Message);return;}
            if(request==null || source!=archive || closing)return;
            long size=0;
            var phases=new[]{"원본 푸는 중","원본 내용 확인 중","다시 압축하는 중","새 파일 검사 중"};
            bool done=await Run("원본 확인 중",job=>{
                size=source.Repack(request.Target,request.Level,job,n=>Window.Dispatcher.Invoke(new Action(()=>{
                    if(!job.Token.IsCancellationRequested)Text("Pending").Text=phases[n-1]+"   "+n+" / 4";
                })),request.KeepImage,layout);
            },null,p=>{
                Text("Status").Text="다시 압축 완료    "+RepackRequest.Change(source.Length,size);
                Text("Status").ToolTip=request.Target;
            });
            if(!done || closing)return;
            int action=Prompt.Repacked(Window,request,source.Length,size,layout);
            if(action==1)await Browse(request.Target,null,false);
            if(action==2)OpenResult(request.Target);
        }
    }

    internal partial class Prompt {
        static TextBlock RepackName(string path) {
            return new TextBlock{Text=Path.GetFileName(path),ToolTip=path,
                FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,10,0,0)};
        }
        internal static RepackRequest Repack(Window owner,Archive source,RepackLayout layout) {
            var p=new Prompt(owner,"다시 압축","다시 압축");
            p.win.Width=520;
            p.body.Children.Add(RepackName(source.FileName));
            long total=source.Items.Where(e=>!e.Folder).Sum(e=>e.Size);
            p.body.Children.Add(p.Caption("원본 "+Entry.Bytes(source.Length)+"   ·   전체 "+source.Items.Count.ToString("N0")+"개 항목"));
            p.Note("전체 파일과 폴더를 새로 압축합니다. 원본은 그대로 유지됩니다.");
            var format=new ComboBox{ItemsSource=new[]{"7Z","ZIP"},SelectedIndex=layout.Image==null?0:1};
            RadioButton keep=null;
            if(layout.Image!=null) {
                p.body.Children.Add(new TextBlock{Text="ZIP 앞에 "+layout.Image+" 이미지가 붙어 있습니다.   "+Entry.Bytes(layout.Prefix),
                    ToolTip=layout.Prefix.ToString("N0")+" 바이트",Foreground=p.Tone("AccentText"),FontWeight=FontWeights.SemiBold,
                    Margin=new Thickness(0,8,0,0)});
                keep=new RadioButton{Content="이미지 다시 붙이기 (ZIP)",Foreground=owner.Foreground,IsChecked=true,Margin=new Thickness(0,0,20,0)};
                var omit=new RadioButton{Content="이미지 제외하고 압축",Foreground=owner.Foreground};
                p.body.Children.Add(Line(keep,omit));
                if(layout.Tail!=0)p.body.Children.Add(p.Caption("ZIP 뒤에 붙은 부가 데이터("+Entry.Bytes(layout.Tail)+")는 제외합니다."));
                format.IsEnabled=false;
                omit.Checked+=delegate{format.IsEnabled=true;};
                keep.Checked+=delegate{format.SelectedIndex=1;format.IsEnabled=false;};
            } else if(layout.Extra)p.Note("ZIP 앞뒤에 붙은 부가 데이터("+Entry.Bytes(layout.Prefix+layout.Tail)+")는 새 파일에서 제외합니다.");
            var level=new ComboBox{ItemsSource=new[]{"저장만","빠르게","표준","최대"},SelectedIndex=3};
            var grid=new Grid();
            for(int i=0;i<2;i++) {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var side=new StackPanel{Margin=i==0?new Thickness(0,0,7,0):new Thickness(7,0,0,0)};
                side.Children.Add(new TextBlock{Text=i==0?"압축 형식":"압축 수준",Style=(Style)owner.Resources["Label"],Margin=new Thickness(0,10,0,6)});
                side.Children.Add(i==0?format:level);
                Grid.SetColumn(side,i);grid.Children.Add(side);
            }
            p.body.Children.Add(grid);
            p.Note("저장 폴더");
            var folder=new TextBox{Text=Path.GetDirectoryName(source.FileName)};
            folder.TextChanged+=delegate{folder.ToolTip=folder.Text;};folder.ToolTip=folder.Text;
            var browse=ActionButton("찾아보기",delegate{folder.Text=Folders.Pick(p.win,folder.Text)??folder.Text;});
            browse.Margin=new Thickness(8,0,0,0);
            var row=new DockPanel();
            DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(folder);p.body.Children.Add(row);
            p.Note("새 파일 이름");
            var name=new TextBox();
            var ext=new TextBlock{VerticalAlignment=VerticalAlignment.Center,MinWidth=40,Margin=new Thickness(9,0,0,0),FontWeight=FontWeights.SemiBold};
            var output=new DockPanel();
            DockPanel.SetDock(ext,Dock.Right);output.Children.Add(ext);output.Children.Add(name);p.body.Children.Add(output);
            string suggested=null;
            Action suggest=()=>{
                ext.Text=format.SelectedIndex==0?".7z":".zip";
                if(suggested!=null && name.Text!=suggested)return;
                if(!Directory.Exists(folder.Text))return;
                string file=Archive.Stem(source.FileName)+" (다시 압축)"+ext.Text;
                suggested=Path.GetFileNameWithoutExtension(Archive.Unique(Path.Combine(folder.Text,file),false));
                name.Text=suggested;
            };
            suggest();
            format.SelectionChanged+=delegate{suggest();};
            folder.LostFocus+=delegate{suggest();};
            browse.Click+=delegate{suggest();};
            p.Note("이미 압축된 자료는 최대 수준에서도 더 커질 수 있습니다.");
            p.body.Children.Add(p.Caption("임시 폴더에 약 "+Entry.Bytes(total)+", 저장 폴더에 새 파일만큼 여유 공간이 필요합니다."+
                (layout.Image==null?"":" 이미지를 다시 붙일 때는 임시 폴더에 새 ZIP을 만들 공간도 필요합니다.")));
            if(layout.Extra) {
                p.win.MaxHeight=SystemParameters.WorkArea.Height;
                p.win.Content=null;
                p.win.Content=new ScrollViewer{Content=p.body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            }
            RepackRequest request=null;
            p.Show(delegate {
                string stem=name.Text;
                if(stem.EndsWith(ext.Text,StringComparison.OrdinalIgnoreCase))stem=Path.GetFileNameWithoutExtension(stem);
                if(String.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new IOException("새 파일 이름을 확인해 주세요.");
                if(!Directory.Exists(folder.Text))throw new IOException("저장할 폴더를 선택해 주세요.");
                string path=source.RepackTarget(Archive.SafePath(folder.Text,stem+ext.Text));
                request=new RepackRequest{Target=path,Level=new[]{0,1,5,9}[level.SelectedIndex],KeepImage=keep!=null && keep.IsChecked==true};
                return true;
            },true);
            return request;
        }
        internal static int Repacked(Window owner,RepackRequest request,long before,long after,RepackLayout layout) {
            var p=new Prompt(owner,"다시 압축 완료","새 파일 열기");
            string target=request.Target;
            p.body.Children.Add(RepackName(target));
            var folder=p.Caption(Path.GetDirectoryName(target));
            folder.TextWrapping=TextWrapping.NoWrap;folder.TextTrimming=TextTrimming.CharacterEllipsis;folder.ToolTip=folder.Text;
            p.body.Children.Add(folder);
            var result=new StackPanel();
            result.Children.Add(new TextBlock{Text="원본  "+Entry.Bytes(before)+"     →     새 파일  "+Entry.Bytes(after),
                ToolTip=before.ToString("N0")+" 바이트 → "+after.ToString("N0")+" 바이트"});
            result.Children.Add(new TextBlock{Text=RepackRequest.Change(before,after),Foreground=p.Tone("AccentText"),
                FontWeight=FontWeights.Bold,FontSize=18,Margin=new Thickness(0,6,0,0)});
            p.body.Children.Add(new Border{Child=result,Margin=new Thickness(0,16,0,4),Padding=new Thickness(15),
                Background=p.Tone("Soft"),CornerRadius=new CornerRadius(8)});
            p.body.Children.Add(p.Caption("파일 경로와 내용을 확인했습니다. 원본은 그대로 남아 있습니다."));
            if(layout.Extra) {
                p.Note(layout.Image==null?"ZIP 앞뒤의 부가 데이터를 제외했습니다.":
                    (request.KeepImage?layout.Image+" 이미지를 새 ZIP 앞에 다시 붙이고 원본과 일치하는지 확인했습니다.":
                    layout.Image+" 이미지를 제외했습니다.")+(layout.Tail==0?"":" ZIP 뒤의 부가 데이터는 제외했습니다."));
                p.body.Children.Add(p.Caption("크기 비교는 원본 전체 기준입니다."));
            }
            int choice=0;
            var close=new Button{Content="닫기",IsCancel=true,Margin=new Thickness(0,0,7,0)};
            var show=ActionButton("폴더 열기",delegate{choice=2;p.win.DialogResult=true;});
            p.submit.Click+=delegate{choice=1;p.win.DialogResult=true;};
            var buttons=Line(close,show,p.submit);buttons.HorizontalAlignment=HorizontalAlignment.Right;
            buttons.Margin=new Thickness(0,22,0,0);p.body.Children.Add(buttons);
            p.win.ShowDialog();
            return choice;
        }
    }
}
