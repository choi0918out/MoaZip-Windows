using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moa {
    // Shell lookup is by type only. Never send an archive path to a file handler.
    internal sealed class FileKind {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct ShellInfo {
            internal IntPtr Icon;
            internal int Index;
            internal uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Display;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] internal string Type;
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string name,uint attributes,out ShellInfo result,uint length,uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        const uint UseFileAttributes=0x10, SmallIcon=1, Icon=0x100, TypeName=0x400;
        static readonly Dictionary<string,FileKind> cache=new Dictionary<string,FileKind>(StringComparer.OrdinalIgnoreCase);
        internal string Label;
        internal ImageSource Image;
        internal static FileKind Get(Entry entry) {
            string ext=entry.Folder?"":Path.GetExtension(entry.Name);
            if(ext.Length>24 || ext.Skip(1).Any(c=>!Char.IsLetterOrDigit(c) && c!='-' && c!='_'))ext="";
            string key=entry.Folder?"/":ext;
            FileKind value;
            if(cache.TryGetValue(key,out value))return value;
            value=new FileKind{Label=entry.Folder?"파일 폴더":ext==""?"파일":ext.Substring(1).ToUpperInvariant()+" 파일"};
            if(cache.Count>=512)return value;
            var info=new ShellInfo();
            try {
                if(SHGetFileInfo("item"+ext,entry.Folder?0x10u:0x80u,out info,(uint)Marshal.SizeOf(typeof(ShellInfo)),
                    UseFileAttributes|SmallIcon|Icon|TypeName)!=IntPtr.Zero) {
                    if(!String.IsNullOrWhiteSpace(info.Type))value.Label=info.Type;
                    if(info.Icon!=IntPtr.Zero) {
                        var image=Imaging.CreateBitmapSourceFromHIcon(info.Icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                        image.Freeze();value.Image=image;
                    }
                }
            } catch(COMException){} catch(ArgumentException){} catch(System.ComponentModel.Win32Exception){}
            finally {if(info.Icon!=IntPtr.Zero)DestroyIcon(info.Icon);}
            cache.Add(key,value);
            return value;
        }
    }

    public sealed partial class Entry {
        public string SizeInBytes {get{return Folder || Size<0?"":Size.ToString("N0");}}
        public string PackedInBytes {get{return Folder || Packed<0?"":Packed.ToString("N0");}}
        public string FileDate {get{return Modified==default(DateTime)?"":TimeText;}}
        public ImageSource NativeIcon {get{return FileKind.Get(this).Image;}}
        public string KindLabel {get{return FileKind.Get(this).Label;}}
    }

    internal sealed partial class Preferences {
        internal Action ViewChanged;
        static readonly string[] viewHints={
            "목록을 넓게 사용하고 위쪽 경로 표시줄로 폴더를 이동합니다.",
            "폴더 구조와 촘촘한 목록을 나란히 표시합니다. 크기는 바이트 단위입니다.",
            "왼쪽에서 폴더를 이동하고 가운데에서 고른 항목의 정보를 오른쪽에서 확인합니다."
        };
        void InitFileView() {
            string[] titles={"기본 목록","탐색기형","상세 패널형"};
            for(int i=0;i<3;i++){
                int index=i;
                var content=new StackPanel();
                content.Children.Add(LayoutDiagram(i));
                content.Children.Add(new TextBlock{Text=titles[i],HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,9,0,0)});
                Radio("Layouts",titles[i],content,()=>{state.Layout=index;RefreshFileView();}).Height=112;
            }
            for(int i=0;i<2;i++) {
                bool system=i==1;
                string title=system?"Windows 아이콘":"모아집 아이콘";
                var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
                foreach(string name in new[]{"폴더","문서.txt","사진.png","기록.zip"}) {
                    var item=new Entry{Relative=name,Folder=name=="폴더"};
                    row.Children.Add(new ContentPresenter{Content=item,ContentTemplate=(DataTemplate)owner.Resources[system?"WindowsSymbol":"MoaSymbol"],
                        Width=18,Height=18,Margin=new Thickness(7,0,7,8)});
                }
                var content=new StackPanel();
                content.Children.Add(row);
                content.Children.Add(new TextBlock{Text=title,HorizontalAlignment=HorizontalAlignment.Center});
                Radio("IconChoices",title,content,()=>{state.SystemIcons=system;RefreshFileView();}).Height=78;
            }
        }
        void RefreshFileView() {
            Find<TextBlock>("LayoutHint").Text=viewHints[state.Layout];
            owner.Resources["FileSymbol"]=owner.Resources[state.SystemIcons?"WindowsSymbol":"MoaSymbol"];
            if(ViewChanged!=null)ViewChanged();
        }
        static Canvas LayoutDiagram(int layout) {
            var area=new Canvas{Width=132,Height=62,IsHitTestVisible=false};
            Action<int,int,int,int,string> box=(x,y,w,h,key)=>{
                var rect=new Border{Width=w,Height=h,CornerRadius=new CornerRadius(Math.Min(3,h/2))};
                rect.SetResourceReference(Border.BackgroundProperty,key);
                Canvas.SetLeft(rect,x);Canvas.SetTop(rect,y);area.Children.Add(rect);
            };
            box(0,0,132,62,"Line");box(1,1,130,60,"Surface");box(2,2,128,9,"Header");
            box(5,5,18,3,"AccentText");
            int left=layout==0?0:36,right=layout==2?96:132;
            if(left!=0) {
                box(35,11,1,50,"Line");box(3,25,30,9,"Selected");
                for(int i=0;i<4;i++)box(i==0?5:10,17+11*i,i==0?21:16,3,i==1?"AccentText":"Muted");
            }
            for(int i=0;i<4;i++) {
                int y=16+i*11;
                box(left+5,y,6,5,i<2?"FolderFill":"AccentText");
                box(left+15,y+1,25-i%2*7,3,"Muted");
                box(right-16,y+1,10,3,"Thumb");
                if(layout!=2)box(right-41,y+1,16,3,"Thumb");
            }
            if(layout==2) {
                box(96,11,1,50,"Line");box(102,17,21,4,"AccentText");
                for(int i=0;i<3;i++)box(102,28+i*9,16+i*3,3,"Muted");
            }
            return area;
        }
    }

    // A flat list of visible nodes allows recycling and avoids recursively laying out deep paths.
    internal sealed class FolderLine {
        internal ArchiveFolder Node;
        public Entry Item {get;set;}
        public string Arrow {get;set;}
        public Visibility ArrowVisible {get;set;}
        public Thickness Indent {get;set;}
        public string PathLabel {get{return Node.Parent==null?Item.Name:Node.Location;}}
    }

    internal partial class App {
        ListBox tree;
        ArchiveFolder treeRoot;
        readonly HashSet<ArchiveFolder> expanded=new HashSet<ArchiveFolder>();
        bool syncingTree;
        int appliedLayout=-1;
        void SetupFileView() {
            tree=C<ListBox>("FolderTree");
            C<Grid>("FilePanes").SizeChanged+=delegate {LimitPanes();};
            tree.SelectionChanged+=delegate{
                var row=tree.SelectedItem as FolderLine;
                if(!syncingTree && row!=null && active==null)Navigate(row.Node,focusList:false);
            };
            tree.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as Button;
                var row=button==null?null:button.DataContext as FolderLine;
                if(row!=null){ToggleFolder(row.Node);e.Handled=true;}
            }));
            tree.PreviewMouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){
                var element=e.OriginalSource as DependencyObject;
                var row=ItemsControl.ContainerFromElement(tree,element) as ListBoxItem;
                if(row!=null && row.IsSelected && (Searching || flatList) && !InsideButton(element)) {
                    Navigate(currentFolder,focusList:false);
                    e.Handled=true;
                }
            };
            tree.PreviewKeyDown+=delegate(object s,KeyEventArgs e){
                if(Keyboard.Modifiers!=ModifierKeys.None || currentFolder==null)return;
                if(e.Key==Key.Right && currentFolder.HasChildren) {
                    if(!expanded.Contains(currentFolder))ToggleFolder(currentFolder);
                    else if(tree.SelectedIndex+1<tree.Items.Count) {
                        tree.SelectedIndex++;
                        tree.ScrollIntoView(tree.SelectedItem);
                    }
                } else if(e.Key==Key.Left || e.Key==Key.Back) {
                    if(e.Key==Key.Left && expanded.Contains(currentFolder) && currentFolder.HasChildren)ToggleFolder(currentFolder);
                    else if(currentFolder.Parent!=null)Navigate(currentFolder.Parent,focusList:false);
                    else if(containers.Count>0)ReturnOutside();
                } else if(e.Key==Key.Enter)Navigate(currentFolder);
                else return;
                e.Handled=true;
            };
        }
        static bool InsideButton(DependencyObject element) {
            for(var node=element;node is Visual;node=VisualTreeHelper.GetParent(node))
                if(node is Button)return true;
            return false;
        }
        void ToggleFolder(ArchiveFolder dir) {
            if(!expanded.Add(dir)) {
                expanded.Remove(dir);
                for(var ancestor=currentFolder.Parent;ancestor!=null;ancestor=ancestor.Parent)
                    if(ancestor==dir){Navigate(dir,focusList:false);break;}
            }
            SyncTree(true);
        }
        void SyncTree(bool rebuild=false) {
            if(mode!=1 || appearance.Layout==0 || currentFolder==null) {
                treeRoot=null;expanded.Clear();tree.ItemsSource=null;return;
            }
            if(treeRoot!=rootFolder){
                expanded.Clear();expanded.Add(rootFolder);treeRoot=rootFolder;rebuild=true;
            }
            for(var dir=currentFolder.Parent;dir!=null;dir=dir.Parent)rebuild|=expanded.Add(dir);
            var existing=tree.SelectedItem as FolderLine;
            if(!rebuild && existing!=null && existing.Node==currentFolder)return;
            syncingTree=true;
            try {
                if(rebuild) {
                    var list=new List<FolderLine>();
                    var pending=new Stack<ArchiveFolder>();
                    pending.Push(rootFolder);
                    while(pending.Count!=0){
                        var node=pending.Pop();
                        bool open=expanded.Contains(node);
                        list.Add(new FolderLine{Node=node,Item=new Entry{Relative=node==rootFolder?Path.GetFileName(archive.DisplayPath):node.Name,Folder=node!=rootFolder},
                            Arrow=open?"\uE70D":"\uE76C",ArrowVisible=node.HasChildren?Visibility.Visible:Visibility.Hidden,
                            Indent=new Thickness(Math.Min(node.Depth,5)*12,0,0,0)});
                        if(open)foreach(var child in node.Children.Reverse())pending.Push(child);
                    }
                    tree.ItemsSource=list;
                }
                var selected=tree.Items.Cast<FolderLine>().First(x=>x.Node==currentFolder);
                if(tree.SelectedItem!=selected)tree.SelectedItem=selected;
                tree.ScrollIntoView(selected);
            } finally {syncingTree=false;}
        }

        void LimitPanes() {
            var grid=C<Grid>("FilePanes");
            if(appliedLayout<=0 || grid.ActualWidth<=0)return;
            // Keep space for the file name after dragging the dividers and then shrinking the window.
            double available=Math.Max(280,grid.ActualWidth-285);
            grid.ColumnDefinitions[0].MaxWidth=Math.Min(360,appliedLayout==2?available*.46:available);
            if(appliedLayout==2)grid.ColumnDefinitions[4].MaxWidth=Math.Min(340,available*.54);
        }
        internal void ApplyFileLayout() {
            int layout=mode==1?appearance.Layout:0;
            bool folders=layout!=0,inspector=layout==2,columns=layout==1;
            if(layout!=appliedLayout) {
                var panes=C<Grid>("FilePanes").ColumnDefinitions;
                Visible("FolderPane",folders);Visible("FolderGrip",folders);
                Visible("Inspector",inspector);Visible("InfoGrip",inspector);
                panes[0].MinWidth=folders?120:0;panes[0].MaxWidth=folders?360:0;
                panes[0].Width=new GridLength(columns?198:folders?172:0);
                panes[4].MinWidth=inspector?160:0;panes[4].MaxWidth=inspector?340:0;
                panes[4].Width=new GridLength(inspector?202:0);
                table.SetResourceReference(DataGrid.RowHeightProperty,columns?"ExplorerRowHeight":"FileRowHeight");
                table.Resources["CellInset"]=new Thickness(columns?6:12,0,columns?6:12,0);
                tree.Tag=columns;
                table.ColumnHeaderHeight=columns?23:34;
                table.GridLinesVisibility=columns?DataGridGridLinesVisibility.Vertical:DataGridGridLinesVisibility.None;
                table.SetResourceReference(DataGrid.VerticalGridLinesBrushProperty,"Rule");
                Text("TreeHeading").Height=table.ColumnHeaderHeight;
                Text("TreeHeading").Padding=new Thickness(12,columns?4:7,0,0);
                ((DataGridTextColumn)table.Columns[1]).Binding=new System.Windows.Data.Binding(columns?"SizeInBytes":"SizeText");
                ((DataGridTextColumn)table.Columns[2]).Binding=new System.Windows.Data.Binding(columns?"PackedInBytes":"PackedText");
                ((DataGridTextColumn)table.Columns[3]).Binding=new System.Windows.Data.Binding(columns?"FileDate":"TimeText");
                table.Columns[1].Header=folders?"원본 크기":"크기";
                table.Columns[1].Width=new DataGridLength(columns?93:112);
                table.Columns[2].Width=new DataGridLength(columns?93:112);
                table.Columns[3].Width=new DataGridLength(columns?135:160);
                table.Columns[5].Width=new DataGridLength(1.22,DataGridLengthUnitType.Star);
                table.Columns[5].MinWidth=100;
                table.Columns[5].Visibility=columns?Visibility.Visible:Visibility.Collapsed;
                table.Columns[3].Visibility=inspector?Visibility.Collapsed:Visibility.Visible;
                table.Columns[2].DisplayIndex=columns?1:2;
                table.Columns[5].DisplayIndex=columns?3:5;
                table.FontSize=columns?13:14;
                appliedLayout=layout;
                LimitPanes();
            }
            table.Columns[2].Visibility=mode==1 && !inspector?Visibility.Visible:Visibility.Collapsed;
            if(columns)foreach(int index in hiddenColumns)table.Columns[index].Visibility=Visibility.Collapsed;
            ArrangeArchiveBar();
            SyncTree();
            UpdateInspector();
            RefreshSide();
        }
        void UpdateInspector() {
            var fields=C<StackPanel>("Properties");
            if(mode!=1 || appearance.Layout!=2 || archive==null || currentFolder==null){
                if(fields.Children.Count>0) {
                    fields.Children.Clear();
                    C<ContentPresenter>("InfoSymbol").Content=null;
                    Text("ItemTitle").Text=Text("ItemKind").Text="";
                    Text("ItemTitle").ToolTip=null;
                }
                return;
            }
            fields.Children.Clear();
            int count=table.SelectedItems.Count;
            var entry=count==1?table.SelectedItem as Entry:null;
            var icon=C<ContentPresenter>("InfoSymbol");
            icon.Content=count==0?new Entry{Relative=Path.GetFileName(archive.DisplayPath)}:entry;
            icon.Visibility=count>1?Visibility.Collapsed:Visibility.Visible;
            var title=Text("ItemTitle");
            title.Text=entry!=null?entry.Name:count==0?Path.GetFileName(archive.DisplayPath):count.ToString("N0")+"개 선택";
            title.ToolTip=entry==null?title.Text:entry.Relative;
            Action<string,string> add=(name,value)=>{
                bool full=name=="수정한 날짜" || value.Length>13;
                var field=new DockPanel{Margin=new Thickness(0,10,0,0)};
                var label=new TextBlock{Text=name,FontSize=12,Margin=full?new Thickness(0,0,0,3):new Thickness(0,0,6,0),
                    VerticalAlignment=VerticalAlignment.Center};
                label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                DockPanel.SetDock(label,full?Dock.Top:Dock.Left);
                field.Children.Add(label);
                field.Children.Add(new TextBlock{Text=value,ToolTip=value,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis,
                    TextAlignment=full?TextAlignment.Left:TextAlignment.Right});
                fields.Children.Add(field);
            };
            if(count==0) {
                Text("ItemKind").Text="압축 파일";
                add("파일 크기",Entry.Bytes(archive.Length));
                add("전체 항목",archive.Items.Count.ToString("N0")+"개");
                add(Searching?"검색 결과":flatList?"목록":"현재 폴더",table.Items.Count.ToString("N0")+"개");
                add("처리 엔진",archive.Engine);
            } else if(entry==null) {
                var selected=table.SelectedItems.Cast<Entry>();
                int folders=selected.Count(x=>x.Folder);
                Text("ItemKind").Text="폴더 "+folders+"개  ·  파일 "+(count-folders)+"개";
                if(folders==0 && selected.All(x=>x.Size>=0)) {
                    decimal total=selected.Sum(x=>(decimal)x.Size);
                    add("원본 크기",total.ToString("N0")+" 바이트");
                }
            } else {
                Text("ItemKind").Text=entry.KindLabel;
                if(entry.Folder) {
                    var folder=rootFolder.Find(entry.Relative);
                    add("바로 아래 항목","폴더 "+folder.DirectoryCount+"개  ·  파일 "+folder.FileCount+"개");
                } else {
                    add("원본 크기",Entry.Bytes(entry.Size));
                    add("압축 크기",Entry.Bytes(entry.Packed));
                }
                add("수정한 날짜",entry.TimeText);
                add("위치",String.IsNullOrEmpty(entry.Parent)?"최상위":entry.Parent);
                if(!entry.Folder)add("암호화",entry.Encrypted?"암호화됨":"없음");
            }
        }
    }
}
