using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Moa {
    internal partial class App {
        string AddLocation {get{return Searching || flatList?"":currentFolder.Location;}}
        bool CanEdit {get{return mode==1 && previewItem==null && archive!=null && archive.EditLimit=="";}}
        void SetupEditing() {
            On("EditAdd",PickEditFiles);
            On("EditFolder",PickEditFolder);
            On("EditDelete",DeleteSelection);
            table.PreviewMouseRightButtonDown+=delegate(object sender,MouseButtonEventArgs e){
                if(mode!=1 || active!=null)return;
                var row=ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) as DataGridRow;
                if(row!=null && !row.IsSelected) {
                    table.UnselectAll();table.SelectedItem=row.Item;
                    table.CurrentCell=new DataGridCellInfo(row.Item,table.Columns[0]);
                } else if(row==null && !OnListChrome(e.OriginalSource as DependencyObject))table.UnselectAll();
            };
            var menu=new ContextMenu{Resources=Window.Resources,Style=(Style)Window.Resources["EncodingPopup"],FontFamily=Window.FontFamily,FontSize=13};
            table.ContextMenu=menu;
            table.ContextMenuOpening+=delegate(object sender,ContextMenuEventArgs e){
                if(mode!=1 || active!=null || OnListChrome(e.OriginalSource as DependencyObject)){e.Handled=true;return;}
                menu.Items.Clear();
                Action<string,string> add=(caption,key)=>{
                    var button=Btn(key);
                    var item=new MenuItem{Style=(Style)Window.Resources["EncodingEntry"],IsEnabled=button.IsEnabled,
                        Header=new TextBlock{Text=caption,MinWidth=146,Margin=new Thickness(0,7,16,7)}};
                    item.Click+=delegate{InvokeAction(key);};
                    menu.Items.Add(item);
                };
                if(table.SelectedItems.Count>0) {
                    add("선택 풀기","Selected");
                    if(Btn("PreviewItem").IsEnabled)add("미리보기","PreviewItem");
                    menu.Items.Add(new Separator());
                }
                add("다시 압축…","Repack");
                if(archive!=null && archive.CanAttachCover && previewItem==null) {
                    var attach=new MenuItem{Style=(Style)Window.Resources["EncodingEntry"],
                        Header=new TextBlock{Text="이미지 붙이기…",MinWidth=146,Margin=new Thickness(0,7,16,7)}};
                    attach.Click+=delegate{AttachCover();};
                    menu.Items.Add(attach);
                }
                menu.Items.Add(new Separator());
                add("파일 추가…","EditAdd");add("폴더 추가…","EditFolder");
                add("선택 삭제       Delete","EditDelete");
            };
        }
        void UpdateEditing(int selected) {
            bool enabled=CanEdit;
            string limit=archive==null?"":archive.EditLimit;
            Btn("EditAdd").IsEnabled=Btn("EditFolder").IsEnabled=enabled;
            Btn("EditDelete").IsEnabled=enabled && selected>0;
            Btn("EditAdd").ToolTip=enabled?"압축 파일에 파일 추가  Insert":limit;
            Btn("EditFolder").ToolTip=enabled?"하위 파일을 포함해 폴더 추가  Ctrl+Insert":limit;
            Btn("EditDelete").ToolTip=enabled?"압축 파일에서 선택한 항목 삭제  Delete":limit;
        }
        void PickEditFiles() {
            if(!CanEdit || active!=null)return;
            var dialog=new OpenFileDialog{Title="압축 파일에 추가",Filter="모든 파일|*.*",Multiselect=true};
            if(dialog.ShowDialog(Window)==true)AddToArchive(dialog.FileNames,AddLocation);
        }
        void PickEditFolder() {
            if(!CanEdit || active!=null)return;
            string path=Folders.Pick(Window,null,"압축 파일에 추가할 폴더 선택");
            if(path!=null)AddToArchive(new[]{path},AddLocation);
        }
        internal string DropFolder(DependencyObject element) {
            var node=ItemsControl.ContainerFromElement(tree,element) as ListBoxItem;
            var line=node==null?null:node.DataContext as FolderLine;
            if(line!=null)return line.Node.Location;
            var row=ItemsControl.ContainerFromElement(table,element) as DataGridRow;
            var item=row==null?null:row.Item as Entry;
            return item!=null && item.Folder?item.Relative:AddLocation;
        }
        DragDropEffects DropEffect(DragEventArgs e) {
            // Never authorize the source to remove originals, including Shift+drop.
            if(dragging || active!=null || (e.AllowedEffects&DragDropEffects.Copy)==0 ||
               !e.Data.GetDataPresent(DataFormats.FileDrop))return DragDropEffects.None;
            return DragDropEffects.Copy;
        }
        internal void ReceiveDrop(string[] files,DependencyObject element) {
            if(files==null || files.Length==0)return;
            if(mode!=1 || previewItem!=null || !(element is Visual) || !C<Grid>("FilePanes").IsAncestorOf(element)) {
                Receive(files);return;
            }
            if(!CanEdit) {
                if(files.All(f=>File.Exists(f) && Archive.Known(f)))Receive(files);
                else Error(archive.EditLimit);
                return;
            }
            string folder=DropFolder(element);
            var original=archive;
            // Finish the external drag before displaying a modal confirmation.
            Window.Dispatcher.BeginInvoke(new Action(()=>{
                if(archive==original && Window.IsVisible)AddToArchive(files,folder);
            }));
        }
        async void AddToArchive(string[] files,string folder){await EditArchive(folder,files,null);}
        async void DeleteSelection() {
            if(!CanEdit || active!=null || table.SelectedItems.Count==0)return;
            await EditArchive(currentFolder.Location,null,table.SelectedItems.Cast<Entry>().ToArray());
        }
        bool EditKey(KeyEventArgs e) {
            if(!CanEdit || Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox)return false;
            if(e.Key==Key.Insert && Keyboard.Modifiers==ModifierKeys.None){PickEditFiles();return true;}
            if(e.Key==Key.Insert && Keyboard.Modifiers==ModifierKeys.Control){PickEditFolder();return true;}
            if(e.Key!=Key.Delete || Keyboard.Modifiers!=ModifierKeys.None || !table.IsKeyboardFocusWithin)return false;
            DeleteSelection();return true;
        }
        internal async Task<bool> EditArchive(string folder,string[] files,Entry[] remove) {
            if(!CanEdit || active!=null || closing)return false;
            var source=archive;
            Archive result=null;
            ArchiveEdit plan=null;
            ArchiveFolder index=null;
            int level=defaults.QuickLevel(Path.GetExtension(source.FileName).Substring(1).ToLowerInvariant());
            return await Run("압축 파일 편집 중",job=>{
                plan=source.PlanEdit(folder,files,remove,job.Token);
                job.Token.ThrowIfCancellationRequested();
                var choice=Window.Dispatcher.Invoke(()=>closing || job.Token.IsCancellationRequested?
                    (DuplicateAction?)null:Prompt.ConfirmEdit(Window,plan));
                if(choice==null)throw new OperationCanceledException();
                result=source.CommitEdit(plan,choice.Value,level,job,()=>Window.Dispatcher.Invoke(new Action(()=>{
                    if(!job.Token.IsCancellationRequested)Text("Pending").Text="편집 결과 검사 중";
                })));
                if(result!=source)index=ArchiveFolder.Build(result,CancellationToken.None);
            },null,p=>{
                if(result==source){Text("Status").Text="기존 파일을 유지했습니다.";return;}
                archive=result;rootFolder=index;secret=null;
                var destination=rootFolder.Find(folder);
                while(folder.Length>0 && destination==rootFolder) {
                    folder=Path.GetDirectoryName(folder)??"";
                    destination=rootFolder.Find(folder);
                }
                if(files==null && (Searching || flatList)) {
                    currentFolder=destination;ShowFolder();
                } else Navigate(destination);
                EncodingLabel();Update();
                Text("Status").Text=files==null?"삭제 완료   "+plan.Removed.Count.ToString("N0")+"개 항목":
                    "추가 완료   "+(plan.Added.Count-plan.Skipped).ToString("N0")+"개 항목"+
                    (plan.Replaced>0?"   ·   덮어쓰기 "+plan.Replaced+"개":"")+
                    (plan.Renamed>0?"   ·   이름 변경 "+plan.Renamed+"개":"")+
                    (plan.Skipped>0?"   ·   건너뜀 "+plan.Skipped+"개":"");
            });
        }
    }
    internal partial class Prompt {
        internal static DuplicateAction? ConfirmEdit(Window owner,ArchiveEdit plan) {
            bool deleting=plan.Removed.Count!=0;
            var entries=deleting?plan.Removed:plan.Added;
            var p=new Prompt(owner,deleting?"선택한 항목을 삭제할까요?":"압축 파일에 추가할까요?",deleting?"삭제":"추가");
            int folders=entries.Count(x=>x.Folder);
            string location=Path.GetFileName(plan.Original.FileName);
            if(!deleting)location+="   ›   "+(plan.Folder==""?"최상위":plan.Folder);
            var path=new TextBlock{Text=location,ToolTip=location,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,
                Foreground=p.Tone("AccentText"),Margin=new Thickness(0,14,0,8)};
            p.body.Children.Add(path);
            p.body.Children.Add(new TextBlock{Text="파일 "+(entries.Count-folders).ToString("N0")+"개    ·    폴더 "+folders.ToString("N0")+"개"});
            var list=new ListBox{Height=Math.Min(130,10+entries.Count*32),Margin=new Thickness(0,10,0,0),Background=p.Tone("Surface"),
                Foreground=p.Tone("Text"),BorderBrush=p.Tone("Line"),Focusable=false,ItemsSource=entries,DisplayMemberPath="Relative"};
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            p.body.Children.Add(list);
            ComboBox options=null;
            if(deleting) {
                p.Note("압축 파일에서만 삭제하며 휴지통으로 이동하지 않습니다."+
                    (folders>0?"\n선택한 폴더 안의 항목도 함께 삭제됩니다.":""));
                var danger=(SolidColorBrush)p.Tone("Failure");
                p.submit.Background=p.submit.BorderBrush=danger;
                p.submit.Foreground=new SolidColorBrush(Theme.Ink(danger.Color));
                p.submit.IsDefault=false;
            } else if(plan.Conflicts.Count>0) {
                p.Note("같은 경로의 파일 "+plan.Conflicts.Count.ToString("N0")+"개를 어떻게 처리할까요?");
                options=new ComboBox{ItemsSource=new[]{"새 파일 이름 변경","같은 파일 건너뛰기","압축 파일 안의 기존 파일 덮어쓰기"},SelectedIndex=0};
                p.body.Children.Add(options);
            } else p.Note("검사를 마치면 이 압축 파일에 저장합니다. 추가하는 원본 파일은 그대로 유지됩니다.");
            if(!p.Show(null,true))return null;
            return options==null?DuplicateAction.Rename:(DuplicateAction)options.SelectedIndex;
        }
    }
}
