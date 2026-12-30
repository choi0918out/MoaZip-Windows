using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Moa {
    // CF_HDROP advertises paths while hovering. Publish the verified selection only on release.
    internal sealed class DragFiles : IDisposable {
        readonly Archive source;
        readonly string target;
        string published;
        internal readonly Entry[] Selection;
        internal readonly DataObject Data;

        internal DragFiles(Archive source,Entry[] selection) {
            this.source=source;
            Selection=selection;
            target=Path.Combine(Path.GetTempPath(),"Moa-"+Guid.NewGuid().ToString("N"));
            var folders=new HashSet<string>(selection.Where(x=>x.Folder).Select(x=>x.Relative),StringComparer.Ordinal);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots=new List<string>();
            bool collision=false;
            foreach(var item in selection) {
                string parent=item.Parent;
                while(!String.IsNullOrEmpty(parent) && !folders.Contains(parent))parent=Path.GetDirectoryName(parent);
                if(!String.IsNullOrEmpty(parent))continue;
                roots.Add(item.Relative);
                if(!names.Add(item.Name))collision=true;
            }
            // Disambiguate identical names in different search results by retaining their folders.
            if(collision)roots=roots.Select(x=>x.Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(roots.Count==0)throw new IOException("끌어 놓을 항목을 선택해 주세요.");
            var paths=roots.Select(x=>Archive.SafePath(target,x)).ToArray();
            Data=new DataObject(DataFormats.FileDrop,paths);
        }
        internal void Prepare(Job job) {
            var ids=source.Expand(Selection);
            if(job.Secret==null && ids.Any(i=>source.Items[(int)i].Encrypted))throw new NeedPassword();
            published=source.Extract(target,ids,job);
            if(published!=target)throw new IOException("임시 폴더를 준비할 수 없습니다. 다시 시도해 주세요.");
        }
        public void Dispose() {
            if(published==null)return;
            if(Directory.Exists(published)) {
                Archive.CheckParents(published);
                Directory.Delete(published,true);
            }
            published=null;
        }
    }

    internal partial class App {
        bool dragging;
        void SetupDragOut() {
            EnableDrag(table);
            EnableDrag(tree);
        }
        void EnableDrag(ItemsControl view) {
            Point start=new Point();
            Entry pressed=null;
            bool keepSelection=false;
            view.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                pressed=null;keepSelection=false;
                if(mode!=1 || active!=null || dragging || e.ClickCount!=1 || Keyboard.Modifiers!=ModifierKeys.None)return;
                var element=e.OriginalSource as DependencyObject;
                var row=ItemsControl.ContainerFromElement(view,element) as FrameworkElement;
                if(row==null || InsideButton(element))return;
                start=e.GetPosition(view);
                if(view==tree) {
                    var line=row.DataContext as FolderLine;
                    if(line!=null && line.Node.Parent!=null)pressed=line.Node.AsEntry();
                    return;
                }
                var cellRow=row as DataGridRow;
                if(cellRow==null)return;
                pressed=cellRow.Item as Entry;
                // Let a click collapse the selection on mouse-up, but keep all rows during drag.
                if(pressed!=null && cellRow.IsSelected && table.SelectedItems.Count>1 && table.CaptureMouse()) {
                    keepSelection=true;
                    e.Handled=true;
                }
            };
            view.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                var item=pressed;
                pressed=null;
                if(!keepSelection)return;
                keepSelection=false;
                view.ReleaseMouseCapture();
                if(item!=null && table.Items.Contains(item)) {
                    table.UnselectAll();
                    table.SelectedItem=item;
                    table.CurrentCell=new DataGridCellInfo(item,table.Columns[0]);
                    table.Focus();
                }
                e.Handled=true;
            };
            view.LostMouseCapture+=delegate(object sender,MouseEventArgs e) {
                if(e.OriginalSource==view){pressed=null;keepSelection=false;}
            };
            view.PreviewMouseMove+=delegate(object sender,MouseEventArgs e) {
                if(pressed==null || e.LeftButton!=MouseButtonState.Pressed || mode!=1 || active!=null || dragging)return;
                var delta=e.GetPosition(view)-start;
                if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                var item=pressed;
                pressed=null;keepSelection=false;
                e.Handled=true;
                if(view.IsMouseCaptureWithin)Mouse.Capture(null);
                if(view==table && !table.SelectedItems.Contains(item))return;
                DragOutside(view,view==tree?new[]{item}:table.SelectedItems.Cast<Entry>().ToArray());
            };
        }
        internal DragFiles BeginDrop(Entry[] items) {
            return new DragFiles(archive,items);
        }
        internal bool PrepareDrop(DragFiles files) {
            bool needs=secret==null && files.Selection.Any(x=>x.Encrypted);
            var task=Run("끌어 놓은 항목 푸는 중",files.Prepare,secret,p=>secret=p,archive.FileName,needs,null,archive.InnerName);
            // OLE expects a synchronous decision. Keep the progress window and cancellation responsive.
            if(!task.IsCompleted) {
                var frame=new DispatcherFrame();
                task.GetAwaiter().OnCompleted(()=>frame.Continue=false);
                Dispatcher.PushFrame(frame);
            }
            return task.IsCompleted && task.GetAwaiter().GetResult();
        }
        void DragOutside(ItemsControl view,Entry[] items) {
            dragging=true;
            try {
                using(var files=BeginDrop(items)) {
                    bool canCopy=false;
                    GiveFeedbackEventHandler feedback=(s,e)=>canCopy=(e.Effects&DragDropEffects.Copy)!=0;
                    QueryContinueDragEventHandler finish=(s,e)=>{
                        if(e.EscapePressed || (e.KeyStates&DragDropKeyStates.RightMouseButton)!=0) {
                            e.Action=DragAction.Cancel;e.Handled=true;
                        } else if((e.KeyStates&DragDropKeyStates.LeftMouseButton)==0) {
                            e.Action=DragAction.Cancel;e.Handled=true;
                            if(canCopy && PrepareDrop(files))e.Action=DragAction.Drop;
                        }
                    };
                    view.PreviewGiveFeedback+=feedback;
                    view.PreviewQueryContinueDrag+=finish;
                    try {DragDrop.DoDragDrop(view,files.Data,DragDropEffects.Copy);}
                    finally {
                        view.PreviewGiveFeedback-=feedback;
                        view.PreviewQueryContinueDrag-=finish;
                    }
                }
            } catch(Exception ex){if(!closing)Error(ex.Message);}
            finally {dragging=false;}
        }
    }
}
