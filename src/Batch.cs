using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Moa {
    internal enum BatchState { Waiting, Running, Done, Failed, Skipped, Cancelled }
    internal sealed class BatchRow : INotifyPropertyChanged {
        static readonly string[] Labels={"대기","진행 중","완료","실패","건너뜀","취소"};
        internal BatchRow(string file) {Source=file;Set(BatchState.Waiting);}
        public string Source {get;private set;}
        public string Name {get{return Path.GetFileName(Source);}}
        public ImageSource Icon {get{return Formats.Image(Source);}}
        public BatchState State {get;private set;}
        public string Label {get{return Labels[(int)State];}}
        public string Detail {get;private set;}
        internal string Outcome;
        internal static string ShortPath(string path) {
            if(path.Length<40)return path;
            string name=Path.GetFileName(path);
            string parent=Path.GetFileName(Path.GetDirectoryName(path));
            return Path.GetPathRoot(path)+"…\\"+(String.IsNullOrEmpty(parent) || parent.Length+name.Length>36?"":parent+"\\")+name;
        }
        public string Summary {get{
            if(State==BatchState.Failed) {
                if(Detail.IndexOf("invalid Zip archive",StringComparison.OrdinalIgnoreCase)>=0)
                    return "ZIP 파일이 손상되었거나 형식이 올바르지 않습니다.";
                return Detail.Split('\r','\n')[0];
            }
            return (String.IsNullOrEmpty(Outcome)?"":Outcome+"  ·  ")+(Path.IsPathRooted(Detail)?ShortPath(Detail):Detail);
        }}
        internal void Preview(int action,string output) {
            if(State!=BatchState.Waiting)return;
            string target=output??Path.GetDirectoryName(Source);
            string text=action==3?"저장 없이 검사":action==2 && output==null?"저장할 폴더를 선택하세요":target;
            if(action==0) {
                try {text=Path.Combine(target,Archive.FolderName(Source));}
                catch(InvalidDataException){text="폴더 이름을 확인할 수 없습니다.";}
            }
            if(Detail!=text)Set(BatchState.Waiting,text);
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal void Set(BatchState state,string detail=null) {
            if(state!=BatchState.Done)Outcome=null;
            State=state;Detail=detail??Path.GetDirectoryName(Source);
            if(PropertyChanged!=null)PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
    }

    internal partial class App {
        internal readonly ObservableCollection<BatchRow> queue=new ObservableCollection<BatchRow>();
        DataGrid batchList;
        bool batchRunning,stopBatch;
        string outputFolder;
        int ActionIndex {get{return C<ComboBox>("BatchMode").SelectedIndex;}}
        void SetupBatch() {
            batchList=C<DataGrid>("BatchList");
            batchList.ItemsSource=queue;
            batchList.SelectionChanged+=delegate{Btn("BatchRemove").IsEnabled=batchList.SelectedItems.Count>0;};
            On("StartBatch",EnterBatch);
            On("BatchAdd",delegate{
                var dialog=new OpenFileDialog{Title="일괄 작업에 추가",Filter=Archive.Filter,Multiselect=true};
                if(dialog.ShowDialog(Window)==true)AddBatch(dialog.FileNames);
            });
            On("BatchRemove",RemoveBatch);
            On("BatchClear",delegate{queue.Clear();UpdateBatch();});
            On("BatchGo",async delegate{await RunBatch();});
            On("BatchReset",delegate{SetBatchPath(null);});
            On("BatchPick",delegate{
                string picked=Folders.Pick(Window,outputFolder);
                if(picked!=null)SetBatchPath(picked);
            });
            C<ComboBox>("BatchMode").SelectionChanged+=delegate{
                if(mode==3)ResetResults();
            };
        }
        void EnterBatch() {if(mode!=3)Switch(3);}
        void ResetBatch() {
            queue.Clear();outputFolder=null;C<ComboBox>("BatchMode").SelectedIndex=0;
        }
        void ResetResults() {
            foreach(var row in queue)row.Set(BatchState.Waiting);
            UpdateBatch();
        }
        internal void SetBatchPath(string path) {
            if(path!=null)path=Path.GetFullPath(path);
            if(String.Equals(outputFolder,path,StringComparison.OrdinalIgnoreCase))return;
            outputFolder=path;ResetResults();
        }
        void RemoveBatch() {
            foreach(var row in batchList.SelectedItems.Cast<BatchRow>().ToArray())queue.Remove(row);
            UpdateBatch();
        }
        void AddBatch(IEnumerable<string> files) {
            var known=new HashSet<string>(queue.Select(x=>x.Source),StringComparer.OrdinalIgnoreCase);
            int excluded=0;
            foreach(string file in files) {
                if(!Archive.Known(file) || Directory.Exists(file)){excluded++;continue;}
                string path=Path.GetFullPath(file);
                if(known.Add(path))queue.Add(new BatchRow(path));
            }
            UpdateBatch();
            if(excluded>0)Error("지원하지 않는 형식이나 폴더 "+excluded+"개를 제외했습니다. 분할 7Z는 첫 번째 .7z.001 파일만 추가하세요.");
        }
        void UpdateBatch() {
            int action=ActionIndex;
            bool test=action==3,combined=action==2;
            foreach(var row in queue)row.Preview(action,outputFolder);
            int done=queue.Count(x=>x.State==BatchState.Done);
            int failed=queue.Count(x=>x.State==BatchState.Failed);
            int skipped=queue.Count(x=>x.State==BatchState.Skipped);
            Visible("BatchEmpty",queue.Count==0);
            Visible("BatchLocation",!test);
            Visible("BatchReset",outputFolder!=null);
            Btn("BatchClear").IsEnabled=queue.Count>0;
            Btn("BatchRemove").IsEnabled=batchList.SelectedItems.Count>0;
            Btn("BatchGo").IsEnabled=!batchRunning && queue.Count>done;
            Btn("BatchGo").Content=done>0 && done<queue.Count?"남은 작업 시작":test?"일괄 검사":"일괄 풀기";
            Text("BatchPath").Text=outputFolder!=null?BatchRow.ShortPath(outputFolder):(combined?"저장할 폴더를 선택하세요":"각 압축 파일이 있는 곳");
            Text("BatchPath").ToolTip=outputFolder??Text("BatchPath").Text;
            Text("BatchTip").Text=new[]{
                "압축 파일 이름으로 각각 새 폴더를 만듭니다.",
                "맨 위에 항목이 하나면 그대로 꺼내고, 여러 개면 새 폴더에 풉니다.",
                "선택한 폴더에 모두 풉니다.",
                "압축 파일을 차례로 읽어 손상 여부를 확인합니다. 디스크에 파일을 풀지 않습니다."
            }[action]+(test?"":"     ·     중복 처리   "+OperationDefaults.Conflicts[(int)defaults.Conflict]);
            Text("BatchTip").ToolTip=test?null:OperationDefaults.Guides[(int)defaults.Conflict];
            Text("BatchTip").SetResourceReference(TextBlock.ForegroundProperty,
                !test && defaults.Conflict==DuplicateAction.Replace?"Failure":"AccentText");
            Text("Status").Text=String.Format("전체 {0}개    완료 {1}개    실패 {2}개    건너뜀 {3}개",queue.Count,done,failed,skipped);
            Text("Info").Text=stopBatch?"작업을 취소했습니다.":failed>0?"결과 위에 마우스를 올려 원인을 확인하세요.":done>0 && done==queue.Count?"모든 작업을 마쳤습니다.":"목록 전체를 순서대로 처리합니다.";
        }
        internal async Task RunBatch() {
            if(batchRunning || active!=null || mode!=3)return;
            int action=ActionIndex;
            if(action==2 && outputFolder==null) {
                string picked=Folders.Pick(Window,null);
                if(picked==null)return;
                SetBatchPath(picked);
            }
            bool test=action==3;
            var todo=queue.Where(x=>x.State!=BatchState.Done).ToArray();
            var inputs=new HashSet<string>(queue.Select(x=>x.Source),StringComparer.OrdinalIgnoreCase);
            string lastDirectory=null;
            batchRunning=true;stopBatch=false;
            Btn("Cancel").Content="전체 취소";
            Visible("BatchProgress",true);
            try {
                for(int i=0;i<todo.Length && !stopBatch && !closing;i++) {
                    var row=todo[i];
                    row.Set(BatchState.Running);
                    batchList.ScrollIntoView(row);
                    string file=row.Source;
                    string directory=outputFolder??Path.GetDirectoryName(file);
                    string result=null;
                    var plan=PlanOutput(defaults.Conflict,inputs);
                    Text("BatchProgress").Text=String.Format("{0} / {1}    {2}",i+1,todo.Length,row.Name);
                    Text("BatchProgress").ToolTip=file;
                    await Run(test?"일괄 검사 중":"일괄 압축 풀기 중",job=>{
                        job.Output=plan;
                        var current=Archive.Open(file,job);
                        if(job.Secret==null && current.Items.Any(x=>x.Encrypted))throw new NeedPassword();
                        if(test) {current.Extract(null,null,job);result="무결성 검사 통과";}
                        else result=current.ExtractInto(directory,(ExtractMode)action,job);
                    },null,p=>{
                        row.Outcome=plan.Summary;
                        row.Set(BatchState.Done,result);
                        if(!test)lastDirectory=directory;
                    },file,false,row);
                }
                if(lastDirectory!=null && !stopBatch && !closing && defaults.OpenAfter(true))OpenResult(lastDirectory);
            } finally {
                batchRunning=false;
                Visible("BatchProgress",false);
                Btn("Cancel").Content="작업 취소";
                if(!closing)UpdateBatch();
                stopBatch=false;
            }
        }
    }
}
