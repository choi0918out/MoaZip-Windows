using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Moa {
    // Only directories need nodes. Keep original file entries and archive order intact.
    internal sealed class ArchiveFolder {
        internal readonly ArchiveFolder Parent;
        internal readonly string Name;
        readonly int depth;
        readonly uint anchor;
        Entry explicitEntry;
        readonly Dictionary<string,ArchiveFolder> folders=new Dictionary<string,ArchiveFolder>(StringComparer.Ordinal);
        readonly List<Entry> files=new List<Entry>();

        internal int Depth {get{return depth;}}
        internal int DirectoryCount {get{return folders.Count;}}
        internal int FileCount {get{return files.Count;}}
        internal bool HasChildren {get{return folders.Count>0;}}
        internal IEnumerable<ArchiveFolder> Children {get{return folders.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase);}}

        ArchiveFolder(ArchiveFolder parent,string name,uint id) {
            Parent=parent;Name=name;anchor=id;
            depth=parent==null?0:parent.depth+1;
        }
        internal static ArchiveFolder Build(Archive archive,CancellationToken token) {
            var root=new ArchiveFolder(null,"",0);
            foreach(Entry item in archive.Items) {
                token.ThrowIfCancellationRequested();
                string[] parts=item.Relative.Split('\\');
                var node=root;
                for(int i=0;i<parts.Length-(item.Folder?0:1);i++) {
                    ArchiveFolder child;
                    if(!node.folders.TryGetValue(parts[i],out child)) {
                        child=new ArchiveFolder(node,parts[i],item.Id);
                        node.folders.Add(parts[i],child);
                    }
                    node=child;
                }
                if(item.Folder)node.explicitEntry=item;
                else node.files.Add(item);
            }
            return root;
        }
        internal string Location {
            get {
                var names=new string[depth];
                for(var dir=this;dir.Parent!=null;dir=dir.Parent)names[dir.depth-1]=dir.Name;
                return String.Join("\\",names);
            }
        }
        internal Entry AsEntry() {
            return explicitEntry??new Entry{Relative=Location,Folder=true,ImplicitFolder=true,Id=anchor};
        }
        internal List<Entry> Rows() {
            var rows=new List<Entry>(folders.Count+files.Count);
            foreach(var dir in Children)
                rows.Add(dir.AsEntry());
            rows.AddRange(files);
            return rows;
        }
        internal ArchiveFolder Find(string path) {
            var dir=this;
            if(!String.IsNullOrEmpty(path))foreach(var name in path.Split('\\')) {
                ArchiveFolder next;
                if(!dir.folders.TryGetValue(name,out next))return this;
                dir=next;
            }
            return dir;
        }
        // The raw entry index stays the same when a ZIP name is decoded with a different code page.
        internal ArchiveFolder Remap(ArchiveFolder root,Archive next) {
            if(depth==0)return root;
            string[] parts=next.Items[(int)anchor].Relative.Split('\\');
            return parts.Length<depth?root:root.Find(String.Join("\\",parts,0,depth));
        }
    }

    internal partial class App {
        ArchiveFolder rootFolder,currentFolder;
        bool flatList,changingLocation;
        bool Searching {get{return !String.IsNullOrWhiteSpace(query.Text);}}
        void SetupNavigation() {
            On("UpFolder",UpFolder);
            On("ArchiveRoot",()=>Navigate(rootFolder));
            On("ClearQuery",()=>{query.Clear();SearchInput.Focus();});
            On("ViewMode",()=> {
                bool showAll=!Searching && !flatList;
                Navigate(currentFolder,null,showAll);
            });
            query.TextChanged+=delegate {
                Visible("Hint",query.Text.Length==0);
                Visible("ClearQuery",query.Text.Length>0);
                if(!changingLocation && mode==1 && currentFolder!=null)ShowFolder();
            };
            table.MouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e) {
                if(mode!=1 || active!=null || e.ChangedButton!=MouseButton.Left)return;
                var row=ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) as DataGridRow;
                if(row!=null && OpenRow(row.Item as Entry))e.Handled=true;
            };
        }
        internal bool OpenRow(Entry item) {
            if(mode!=1 || active!=null || item==null)return false;
            if(item.Folder)Navigate(rootFolder.Find(item.Relative));
            else if(archive.CanLaunch(item))LaunchExecutable(item);
            else if(PreviewData.Kind(item)!=PreviewKind.None)OpenPreview(item);
            else Extract(true,false,item);
            return true;
        }
        internal void Reveal(Entry item) {Navigate(rootFolder.Find(item.Parent),item);}
        void UpFolder() {
            if(Searching || flatList){Navigate(currentFolder);return;}
            if(currentFolder.Parent!=null)Navigate(currentFolder.Parent,null,false,currentFolder.Name);
            else if(containers.Count>0)ReturnOutside();
        }
        bool NavigationKey(KeyEventArgs e) {
            if(mode!=1)return false;
            if(Keyboard.Modifiers==ModifierKeys.Alt && (e.SystemKey==Key.Up || e.Key==Key.Up)) {
                UpFolder();return true;
            }
            if(Keyboard.Modifiers!=ModifierKeys.None || !table.IsKeyboardFocusWithin)return false;
            if(e.Key==Key.Back){UpFolder();return true;}
            return e.Key==Key.Enter && table.SelectedItems.Count==1 && OpenRow(table.SelectedItem as Entry);
        }
        void Navigate(ArchiveFolder folder,Entry reveal=null,bool all=false,string child=null,bool focusList=true) {
            currentFolder=folder;flatList=all;
            changingLocation=true;
            try{query.Clear();}finally{changingLocation=false;}
            ShowFolder();
            if(child!=null)reveal=table.Items.Cast<Entry>().FirstOrDefault(x=>x.Folder && x.Name==child);
            if(focusList)table.Focus();
            if(table.Items.Count>0) {
                object row=reveal??table.Items[0];
                table.CurrentCell=new DataGridCellInfo(row,table.Columns[0]);
                if(reveal!=null)table.SelectedItem=reveal;
                table.ScrollIntoView(row);
            }
        }
        void ShowFolder() {
            EndBox();
            string key=query.Text.Trim();
            bool global=flatList || Searching;
            table.UnselectAll();
            table.Columns[4].Visibility=global?Visibility.Visible:Visibility.Collapsed;
            table.ItemsSource=global?archive.Items:currentFolder.Rows();
            table.Items.Filter=Searching?(Predicate<object>)(x=>((Entry)x).Relative.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0):null;
            foreach(var column in table.Columns)column.SortDirection=null;
            Btn("UpFolder").IsEnabled=global || currentFolder.Parent!=null || containers.Count>0;
            Btn("UpFolder").ToolTip=global?"폴더 보기로 돌아가기":"상위 폴더  Alt+↑";
            Text("ViewIcon").Text=global?"\uE8FD":"\uEA37";
            Text("ViewLabel").Text=global?"폴더 보기":"전체 목록";
            Btn("ViewMode").ToolTip=global?"보고 있던 폴더로 돌아갑니다.":"압축 파일의 모든 항목을 한 목록에 표시합니다.";
            ShowPath(global);
            ApplyFileLayout();
            Update();
        }
        void ShowPath(bool global) {
            var bar=C<StackPanel>("Crumbs");
            bar.Children.Clear();
            bar.ToolTip=global || currentFolder.Parent==null?null:currentFolder.Location;
            var nodes=new Stack<ArchiveFolder>();
            var dir=currentFolder;
            while(!global && dir.Parent!=null && nodes.Count<3){nodes.Push(dir);dir=dir.Parent;}
            if(global)AddCrumb(Searching?"전체 검색 결과":"전체 목록",null);
            else {
                if(dir.Parent!=null)AddCrumb("…",dir);
                foreach(var node in nodes)AddCrumb(node.Name,node);
            }
        }
        void AddCrumb(string name,ArchiveFolder folder) {
            var bar=C<StackPanel>("Crumbs");
            var arrow=new TextBlock{Text="\uE76C",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(1,0,1,0)};
            arrow.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            bar.Children.Add(arrow);
            var label=new TextBlock{Text=name,MaxWidth=name=="…"?20:88,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis};
            if(folder==null || folder==currentFolder) {
                label.SetResourceReference(TextBlock.ForegroundProperty,"AccentText");
                label.FontWeight=FontWeights.SemiBold;
                label.VerticalAlignment=VerticalAlignment.Center;
                label.Margin=new Thickness(7,0,0,0);
                label.ToolTip=folder==null?name:folder.Location;
                bar.Children.Add(label);
            } else {
                var button=new Button{Content=label,Height=30,Style=(Style)Window.Resources["Bare"],ToolTip=folder.Location};
                button.Click+=delegate{Navigate(folder);};
                bar.Children.Add(button);
            }
        }
    }
}
