using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Controls.Primitives;

namespace Moa {
    // Advertise names only for Explorer's drag feedback. Never hand these paths to Drop.
    internal sealed class DragFiles {
        readonly Archive source;
        internal readonly Entry[] Selection;
        internal readonly string[] Roots;
        internal readonly DataObject Data;

        internal DragFiles(Archive source,Entry[] selection) {
            this.source=source;
            Selection=selection;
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
            // Preserve parent paths only when the selected names would collide.
            if(collision)roots=roots.Select(x=>x.Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(roots.Count==0)throw new IOException("끌어 놓을 항목을 선택해 주세요.");
            Roots=roots.ToArray();
            var prefix=Path.Combine(Path.GetPathRoot(Environment.SystemDirectory),"Moa-"+Guid.NewGuid().ToString("N"));
            Data=new DataObject(DataFormats.FileDrop,Roots.Select(x=>Archive.SafePath(prefix,Path.GetFileName(x))).ToArray());
        }
        internal void ExtractTo(string directory,Job job) {
            job.Token.ThrowIfCancellationRequested();
            var ids=source.Expand(Selection);
            if(job.Secret==null && ids.Any(i=>source.Items[(int)i].Encrypted))throw new NeedPassword();
            source.Extract(directory,ids,job,ExtractMode.Here,Roots);
        }
    }

    internal partial class App {
        bool dragging;
        void SetupDragOut() {
            edgeScroll.Tick+=delegate{ScrollBox();};
            Window.Closed+=delegate{EndBox();};
            EnableDrag(table);
            EnableDrag(tree);
        }
        // Keep the anchor in item coordinates so auto-scrolling never changes the first row.
        Point boxAnchor;
        int rangeFirst,rangeEnd;
        bool drawingBox,updatingSelection;
        HashSet<object> retained;
        readonly DispatcherTimer edgeScroll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        ScrollViewer listScroll;
        static T Descendant<T>(DependencyObject node) where T:DependencyObject {
            if(node is T)return (T)node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
                var found=Descendant<T>(VisualTreeHelper.GetChild(node,i));
                if(found!=null)return found;
            }
            return null;
        }
        static bool OnListChrome(DependencyObject element) {
            for(var n=element;n is Visual;n=VisualTreeHelper.GetParent(n))
                if(n is ScrollBar || n is DataGridColumnHeader || n is Thumb)return true;
            return false;
        }
        double TopOffset {
            get {return listScroll==null?0:listScroll.VerticalOffset*table.RowHeight;}
        }
        internal void StartBox(Point start,bool additive) {
            listScroll=Descendant<ScrollViewer>(table);
            boxAnchor=new Point(start.X,start.Y+TopOffset);
            retained=additive?new HashSet<object>(table.SelectedItems.Cast<object>()):null;
            if(!additive)table.UnselectAll();
            rangeFirst=rangeEnd=0;
            drawingBox=true;
            edgeScroll.Start();
        }
        internal void MoveBox(Point p) {
            if(!drawingBox)return;
            double top=table.ColumnHeaderHeight,bottom=table.ActualHeight;
            if(bottom<=top || table.Items.Count==0)return;
            double x=Math.Max(0,Math.Min(table.ActualWidth,p.X));
            double y=Math.Max(top,Math.Min(bottom,p.Y));
            double anchor=Math.Max(top,Math.Min(bottom,boxAnchor.Y-TopOffset));
            var rect=C<Border>("RangeBox");
            rect.Margin=new Thickness(Math.Min(x,boxAnchor.X),Math.Min(y,anchor),0,0);
            rect.Width=Math.Max(1,Math.Abs(x-boxAnchor.X));
            rect.Height=Math.Max(1,Math.Abs(y-anchor));
            rect.Visibility=Visibility.Visible;
            double endY=y+TopOffset;
            int first=Math.Max(0,(int)Math.Floor((Math.Min(boxAnchor.Y,endY)-top)/table.RowHeight));
            int end=Math.Min(table.Items.Count,1+(int)Math.Floor((Math.Max(boxAnchor.Y,endY)-top)/table.RowHeight));
            first=Math.Min(first,end);
            if(rangeFirst==first && rangeEnd==end)return;
            updatingSelection=true;
            try {
                SetRange(rangeFirst,Math.Min(rangeEnd,first),false);
                SetRange(Math.Max(rangeFirst,end),rangeEnd,false);
                SetRange(first,Math.Min(end,rangeFirst),true);
                SetRange(Math.Max(first,rangeEnd),end,true);
                rangeFirst=first;rangeEnd=end;
            } finally {updatingSelection=false;}
            Update();
        }
        void SetRange(int from,int to,bool selected) {
            for(int i=from;i<to;i++) {
                object item=table.Items[i];
                if(retained!=null && retained.Contains(item))continue;
                if(selected)table.SelectedItems.Add(item);
                else table.SelectedItems.Remove(item);
            }
        }
        internal void EndBox() {
            if(!drawingBox)return;
            drawingBox=false;edgeScroll.Stop();retained=null;
            Visible("RangeBox",false);
            if(table.IsMouseCaptured)table.ReleaseMouseCapture();
        }
        void ScrollBox() {
            if(!drawingBox || listScroll==null || !table.IsMouseCaptured)return;
            var p=Mouse.GetPosition(table);
            if(p.Y<table.ColumnHeaderHeight+6)listScroll.LineUp();
            else if(p.Y>table.ActualHeight-8)listScroll.LineDown();
            else return;
            listScroll.UpdateLayout();
            MoveBox(p);
        }
        internal static bool SelectByDrag(bool blank,bool selected,bool inList,Vector delta) {
            return blank || (!selected && inList && Math.Abs(delta.Y)>Math.Abs(delta.X));
        }
        void EnableDrag(ItemsControl view) {
            Point start=new Point();
            Entry pressed=null;
            bool keepSelection=false,blank=false,wasSelected=false,additive=false;
            view.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                pressed=null;keepSelection=blank=false;
                if(mode!=1 || active!=null || dragging || e.ClickCount!=1)return;
                var element=e.OriginalSource as DependencyObject;
                if(OnListChrome(element) || InsideButton(element))return;
                var row=ItemsControl.ContainerFromElement(view,element) as FrameworkElement;
                start=e.GetPosition(view);
                if(view==tree) {
                    var line=row==null?null:row.DataContext as FolderLine;
                    if(line!=null && line.Node.Parent!=null)pressed=line.Node.AsEntry();
                    return;
                }
                var cellRow=row as DataGridRow;
                if(cellRow==null) {
                    if(start.Y<table.ColumnHeaderHeight)return;
                    additive=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
                    table.Focus();
                    if(!additive)table.UnselectAll();
                    blank=table.CaptureMouse();
                    e.Handled=true;
                    return;
                }
                if(Keyboard.Modifiers!=ModifierKeys.None)return;
                pressed=cellRow.Item as Entry;
                wasSelected=cellRow.IsSelected;
                if(pressed!=null && wasSelected && table.SelectedItems.Count>1 && table.CaptureMouse()) {
                    keepSelection=true;
                    e.Handled=true;
                }
            };
            view.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
                var item=pressed;
                pressed=null;
                if(view==table && (drawingBox || blank)) {
                    blank=false;
                    if(drawingBox){MoveBox(e.GetPosition(table));EndBox();}
                    else table.ReleaseMouseCapture();
                    e.Handled=true;
                    return;
                }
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
                if(e.OriginalSource==view) {
                    pressed=null;keepSelection=blank=false;
                    if(view==table)EndBox();
                }
            };
            view.PreviewMouseMove+=delegate(object sender,MouseEventArgs e) {
                if(e.LeftButton!=MouseButtonState.Pressed || mode!=1 || active!=null || dragging)return;
                var p=e.GetPosition(view);
                if(view==table && drawingBox){MoveBox(p);e.Handled=true;return;}
                if(pressed==null && !blank)return;
                var delta=p-start;
                if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                var item=pressed;
                bool select=view==table && SelectByDrag(blank,wasSelected,
                    p.X>=0 && p.X<table.ActualWidth && p.Y>=table.ColumnHeaderHeight && p.Y<table.ActualHeight,delta);
                bool extend=blank && additive;
                pressed=null;keepSelection=blank=false;
                e.Handled=true;
                if(view.IsMouseCaptureWithin)Mouse.Capture(null);
                if(select) {
                    if(table.CaptureMouse()) {StartBox(start,extend);MoveBox(p);}
                    return;
                }
                if(view==table && !table.SelectedItems.Contains(item))return;
                DragOutside(view,view==tree?new[]{item}:table.SelectedItems.Cast<Entry>().ToArray());
            };
        }
        internal DragFiles BeginDrop(Entry[] items) {
            return new DragFiles(archive,items);
        }
        internal async Task<bool> ExtractDrop(DragFiles files,string destination) {
            bool needs=secret==null && files.Selection.Any(x=>x.Encrypted);
            var plan=PlanOutput(defaults.Conflict);
            return await Run("끌어 놓은 항목 푸는 중",job=>{
                job.Output=plan;
                files.ExtractTo(destination,job);
            },secret,p=>{
                secret=p;
                CompletedExtraction(destination,plan,false,false);
            },archive.FileName,needs,null,archive.InnerName);
        }
        async void DragOutside(ItemsControl view,Entry[] items) {
            dragging=true;
            try {
                var files=BeginDrop(items);
                DropLocation release=null;
                bool canCopy=false,released=false;
                GiveFeedbackEventHandler feedback=(s,e)=>canCopy=(e.Effects&DragDropEffects.Copy)!=0;
                QueryContinueDragEventHandler finish=(s,e)=>{
                    bool cancel=e.EscapePressed || (e.KeyStates&DragDropKeyStates.RightMouseButton)!=0;
                    if(!cancel && (e.KeyStates&DragDropKeyStates.LeftMouseButton)!=0)return;
                    // End OLE before asking Explorer for its view. MoaZip owns the actual write.
                    e.Action=DragAction.Cancel;e.Handled=true;
                    if(!cancel && canCopy){release=DropLocation.Capture();released=true;}
                };
                view.PreviewGiveFeedback+=feedback;
                view.PreviewQueryContinueDrag+=finish;
                try {DragDrop.DoDragDrop(view,files.Data,DragDropEffects.Copy);}
                finally {
                    view.PreviewGiveFeedback-=feedback;
                    view.PreviewQueryContinueDrag-=finish;
                }
                if(!released || !Window.IsVisible)return;
                string destination;
                var shell=C<Grid>("Shell");
                shell.IsEnabled=false;
                try {
                    destination=release==null?null:await release.ResolveAsync();
                } finally {shell.IsEnabled=true;}
                if(!Window.IsVisible || closing)return;
                if(destination==null)destination=Folders.Pick(Window,null,"놓은 위치를 확인할 수 없습니다. 압축을 풀 폴더를 선택하세요.");
                if(destination!=null)await ExtractDrop(files,destination);
            } catch(Exception ex){if(!closing && Window.IsVisible)Error(ex.Message);}
            finally {dragging=false;}
        }
    }
}
