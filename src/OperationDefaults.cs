using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Moa {
    internal sealed class OperationDefaults {
        internal int Format,Level,Finish;
        internal string PackFolder,ExtractFolder;
        internal ExtractMode Mode;
        internal DuplicateAction Conflict;
        internal static readonly string[] Methods={"파일명으로 새 폴더 만들기","알아서 풀기","지정한 위치에 바로 풀기"};
        internal static readonly string[] Conflicts={"자동으로 이름 변경","기존 파일 건너뛰기","기존 파일 덮어쓰기","파일마다 묻기"};
        internal static readonly string[] Guides={
            "이름이 같으면 파일이나 폴더에 (2), (3)을 붙입니다. 기존 항목은 그대로 둡니다.",
            "같은 이름의 폴더는 합치고, 이미 있는 파일은 그대로 둡니다.",
            "같은 이름의 폴더는 합칩니다. 중복 파일은 확인 없이 교체되며 되돌릴 수 없습니다.",
            "같은 이름의 폴더는 합치고, 파일이 겹칠 때마다 처리 방법을 묻습니다."
        };
        internal bool OpenAfter(bool quick){return Finish==1 || (!quick && Finish==0);}
        internal int LevelIndex(int type) {
            if(type==2)return 0;
            if(Level==0 || (Level==1 && type>=3))return type==4?1:2;
            return Level-1;
        }
        internal int QuickLevel(string extension) {
            int type=extension=="zst"?3:extension=="lz4"?4:extension=="7z"?1:0;
            return new[]{0,1,5,9}[LevelIndex(type)];
        }
        internal static string Resolve(string configured,string source) {
            string path=configured??Path.GetDirectoryName(source);
            if(!Directory.Exists(path))throw new IOException("설정한 저장 폴더를 찾을 수 없습니다. 설정에서 위치를 변경하세요.\n"+path);
            return path;
        }
        static string Folder(string text) {
            if(text=="-")return null;
            if(!Path.IsPathRooted(text) || !String.Equals(Path.GetFullPath(text),text,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return text;
        }
        internal static OperationDefaults Load(string path) {
            try {
                if(File.Exists(path) && new FileInfo(path).Length<4096) {
                    string[] lines=File.ReadAllLines(path);
                    if(lines.Length==3) {
                        int[] n=lines[0].Split(',').Select(x=>Int32.Parse(x)).ToArray();
                        if(n.Length==5 && n.All(x=>x>=0) && n[0]<=4 && n[1]<=4 && n[2]<=2 && n[3]<=3 && n[4]<=2)
                            return new OperationDefaults{Format=n[0],Level=n[1],Mode=(ExtractMode)n[2],
                                Conflict=(DuplicateAction)n[3],Finish=n[4],PackFolder=Folder(lines[1]),ExtractFolder=Folder(lines[2])};
                    }
                }
            } catch(IOException){}catch(UnauthorizedAccessException){}catch(FormatException){}
              catch(OverflowException){}catch(ArgumentException){}catch(NotSupportedException){}catch(InvalidDataException){}
            return new OperationDefaults();
        }
        internal void Save(string path) {
            Performance.WriteSetting(path,String.Join(",",Format,Level,(int)Mode,(int)Conflict,Finish)+"\n"+(PackFolder??"-")+"\n"+(ExtractFolder??"-"));
        }
    }

    internal sealed partial class Preferences {
        internal OperationDefaults Options {get;private set;}
        string packFolder,extractFolder;
        int page;
        ComboBox Box(string name){return Find<ComboBox>(name);}
        internal void ShowPage(int index) {
            page=index;
            for(int i=0;i<6;i++) {
                var button=Find<Button>("Page"+i);
                button.SetResourceReference(Button.BackgroundProperty,i==page?"Selected":"Page");
                button.SetResourceReference(Button.ForegroundProperty,i==page?"AccentText":"Text");
                button.FontWeight=i==page?FontWeights.SemiBold:FontWeights.Normal;
                Find<StackPanel>("Panel"+i).Visibility=page==i?Visibility.Visible:Visibility.Collapsed;
            }
            Find<Button>("Reset").Visibility=page==4?Visibility.Collapsed:Visibility.Visible;
            Find<TextBlock>("RegistrationNote").Visibility=page==4?Visibility.Visible:Visibility.Collapsed;
            if(page==4)RefreshAssociations();
            Find<ScrollViewer>("PageScroll").ScrollToTop();
        }
        void RefreshFolders() {
            var pack=Find<TextBlock>("PackPath");var extract=Find<TextBlock>("ExtractPath");
            pack.Text=packFolder??"원본 파일이 있는 폴더";pack.ToolTip=pack.Text;
            extract.Text=extractFolder??"압축 파일이 있는 폴더";extract.ToolTip=extract.Text;
            Find<Button>("PackClear").IsEnabled=packFolder!=null;
            Find<Button>("ExtractClear").IsEnabled=extractFolder!=null;
        }
        void SetOptions(OperationDefaults value,int index) {
            if(index==1) {
                Box("PackFormat").SelectedIndex=value.Format;
                Box("PackLevel").SelectedIndex=value.Format==2?1:value.Format>=3 && value.Level==1?0:value.Level;
                packFolder=value.PackFolder;
            } else {
                Box("ExtractMethod").SelectedIndex=(int)value.Mode;
                Box("ExtractConflict").SelectedIndex=(int)value.Conflict;
                Box("ExtractFinish").SelectedIndex=value.Finish;
                extractFolder=value.ExtractFolder;
            }
            RefreshFolders();
        }
        void InitOperations(OperationDefaults value) {
            for(int i=0;i<6;i++){int index=i;Link("Page"+i,()=>ShowPage(index));}
            Box("PackFormat").ItemsSource=new[]{"ZIP","7Z","TAR","Zstandard","LZ4"};
            foreach(string label in new[]{"형식별 권장 수준","저장만","빠르게","표준","최대"})
                Box("PackLevel").Items.Add(new ComboBoxItem{Content=label});
            Box("PackFormat").SelectionChanged+=delegate(object sender,SelectionChangedEventArgs e) {
                int format=Box("PackFormat").SelectedIndex;
                Box("PackLevel").IsEnabled=format!=2;
                if(format==2)Box("PackLevel").SelectedIndex=1;
                else if(Box("PackLevel").SelectedIndex==1 && (format>=3 || e.RemovedItems.Contains("TAR")))
                    Box("PackLevel").SelectedIndex=0;
                ((ComboBoxItem)Box("PackLevel").Items[1]).IsEnabled=format<3;
            };
            Box("ExtractMethod").ItemsSource=OperationDefaults.Methods;
            Box("ExtractConflict").ItemsSource=OperationDefaults.Conflicts;
            Box("ExtractFinish").ItemsSource=new[]{"위치 선택 창에서 풀 때만 열기","항상 열기","열지 않기"};
            Box("ExtractConflict").SelectionChanged+=delegate {
                var note=Find<TextBlock>("ConflictGuide");
                int index=Box("ExtractConflict").SelectedIndex;
                if(index<0)return;
                note.Text=OperationDefaults.Guides[index];
                note.SetResourceReference(TextBlock.ForegroundProperty,index==2?"Failure":"AccentText");
            };
            Link("PackPick",delegate{packFolder=Folders.Pick(Host,packFolder)??packFolder;RefreshFolders();});
            Link("ExtractPick",delegate{extractFolder=Folders.Pick(Host,extractFolder)??extractFolder;RefreshFolders();});
            Link("PackClear",delegate{packFolder=null;RefreshFolders();});
            Link("ExtractClear",delegate{extractFolder=null;RefreshFolders();});
            SetOptions(value,1);SetOptions(value,2);ShowPage(0);
        }
        void SaveSettings(string path,string optionsPath) {
            if(Theme.Normalize(hex.Text)==null){ShowPage(0);hex.Focus();return;}
            var value=new OperationDefaults{Format=Box("PackFormat").SelectedIndex,Level=Box("PackFormat").SelectedIndex==2?0:Box("PackLevel").SelectedIndex,
                Mode=(ExtractMode)Box("ExtractMethod").SelectedIndex,Conflict=(DuplicateAction)Box("ExtractConflict").SelectedIndex,
                Finish=Box("ExtractFinish").SelectedIndex,PackFolder=packFolder,ExtractFolder=extractFolder};
            var previous=Theme.Load(path);
            var undo=SaveUpdates();
            try {
                state.Save(path);
                try {value.Save(optionsPath);}
                catch {previous.Save(path);throw;}
            } catch {if(undo!=null)undo();throw;}
            Options=value;Host.DialogResult=true;
        }
    }
}
