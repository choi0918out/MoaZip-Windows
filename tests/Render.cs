using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Moa;
using System.IO.Compression;
using System.Linq;
using System.Text;
class Render {
    static void Save(App app,string name,bool minimum=false) {
        Save(app,name,minimum?new Size(800,518):new Size(920,606));
    }
    static Grid Arrange(App app,Size size) {
        var w=app.Window;
        var grid=(Grid)w.Content; grid.Background=w.Background;
        grid.Measure(size);grid.Arrange(new Rect(size));grid.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));grid.UpdateLayout();
        return grid;
    }
    static void Save(App app,string name,Size size) {
        var grid=Arrange(app,size);
        var img=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
        img.Render(grid);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(img));
        using(var file=File.Create("build/"+name+".png")) png.Save(file);
    }
    static void Wait(Func<bool> ready) {
        DateTime until=DateTime.UtcNow.AddSeconds(10);
        while(DateTime.UtcNow<until && !ready())Dispatcher.CurrentDispatcher.Invoke(
            DispatcherPriority.Background,new Action(()=>System.Threading.Thread.Sleep(5)));
        if(!ready())throw new Exception("Timed out waiting for ZIP UI");
    }
    static Rect Bounds(Window w,string name) {
        var item=(FrameworkElement)w.FindName(name);
        if(item.Visibility!=Visibility.Visible || item.ActualWidth<=0 || item.ActualHeight<=0)
            throw new Exception("요소가 보이지 않음 "+name);
        return new Rect(item.TranslatePoint(new Point(),(Grid)w.Content),item.RenderSize);
    }
    static void CheckCoverBounds(Window w,string path) {
        var body=Bounds(w,"BrowserBody");
        var panel=Bounds(w,"CoverPanel");
        var list=Bounds(w,"ListFrame");
        var settings=Bounds(w,"Settings");
        if(panel.Left!=body.Left || panel.Bottom!=body.Bottom || panel.Right+8>list.Left ||
            list.Top!=body.Top || list.Bottom!=body.Bottom || list.Right!=body.Right || list.Width<body.Width*.60 ||
            settings.Width!=body.Width || settings.Top<=body.Bottom || !settings.Contains(Bounds(w,"Save")))
            throw new Exception("이미지와 목록 또는 압축 설정 배치");
        var table=(DataGrid)w.FindName("List");
        if(table.Columns[4].ActualWidth<80 || table.Columns.Where(c=>c.Visibility==Visibility.Visible).Sum(c=>c.ActualWidth)>table.ActualWidth+1)
            throw new Exception("목록 가로 잘림");
        var file=(TextBlock)w.FindName("CoverFile");
        var frame=Bounds(w,"CoverFrame");
        var preview=Bounds(w,"CoverPreview");
        var zip=Bounds(w,"ZipExt");
        var picture=Bounds(w,"PictureExt");
        if(!frame.Contains(preview) || preview.Height<(body.Height<260?80:124) || preview.Width<134 ||
            frame.Bottom>Bounds(w,"CoverLabel").Top || zip.Top<frame.Bottom || zip.Top!=picture.Top ||
            zip.Width<118 || picture.Width<118 || zip.Height<30 || picture.Height<30 || zip.Right>=picture.Left ||
            Bounds(w,"RemoveCover").Width<42 || (string)((Border)w.FindName("CoverFrame")).ToolTip!=path)
            throw new Exception("이미지 크기 또는 저장 형식 배치 "+preview+" / "+panel);
        var names=new[]{"CoverFrame","RemoveCover","CoverLabel","ZipExt","PictureExt","CoverHint","CoverWarning","CoverFile"};
        if(file.Visibility==Visibility.Collapsed)names=names.Take(names.Length-1).ToArray();
        panel.Inflate(-4,-4);
        foreach(string name in names) {
            Rect rect=Bounds(w,name);
            if(!panel.Contains(rect) || names.Where(other=>other!=name).Select(other=>Rect.Intersect(rect,Bounds(w,other)))
                .Any(overlap=>overlap.Width>0 && overlap.Height>0))throw new Exception("이미지 설정 잘림 또는 겹침 "+name);
            var label=w.FindName(name) as TextBlock;
            if(label!=null && label!=file && LayoutInformation.GetLayoutClip(label)!=null)
                throw new Exception("안내 문구 잘림 "+name);
        }
    }
    static void CoverLandscape(string path) {
        using(var image=new System.Drawing.Bitmap(960,540))
        using(var g=System.Drawing.Graphics.FromImage(image)) {
            g.Clear(System.Drawing.Color.LightSkyBlue);
            g.FillEllipse(System.Drawing.Brushes.Gold,680,50,154,154);
            g.FillPolygon(System.Drawing.Brushes.SlateBlue,new[]{
                new System.Drawing.Point(0,380),new System.Drawing.Point(320,90),new System.Drawing.Point(660,380)});
            g.FillEllipse(System.Drawing.Brushes.Teal,240,225,1000,380);
            g.FillRectangle(System.Drawing.Brushes.SteelBlue,0,380,960,160);
            g.FillRectangle(System.Drawing.Brushes.Coral,350,435,210,42);
            g.FillPolygon(System.Drawing.Brushes.Ivory,new[]{
                new System.Drawing.Point(370,418),new System.Drawing.Point(470,285),new System.Drawing.Point(470,418)});
            image.Save(path,System.Drawing.Imaging.ImageFormat.Jpeg);
        }
    }
    static void CheckCover(App app) {
        string root=Directory.CreateDirectory(Path.GetFullPath("build/cover-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            var w=app.Window;
            var format=(ComboBox)w.FindName("Format");
            var panel=(Border)w.FindName("CoverPanel");
            var zip=(RadioButton)w.FindName("ZipExt");
            var picture=(RadioButton)w.FindName("PictureExt");
            var preview=(Image)w.FindName("CoverPreview");
            var status=(TextBlock)w.FindName("CoverStatus");
            var save=(Button)w.FindName("Save");
            var pick=(Button)w.FindName("PickCover");
            string[] data=new[]{"여행 메모","준비물","교통편","숙소 정보","여행 경비","첫날 일정","맛집 목록","해변 산책",
                "요트 체험","기념품","마지막 날에 방문했던 장소와 다시 가고 싶은 곳","돌아오는 길"}.Select(n=>Path.Combine(root,n+".txt")).ToArray();
            foreach(string name in data)File.WriteAllText(name,Path.GetFileNameWithoutExtension(name));
            app.Switch(2);format.SelectedIndex=0;app.Receive(data);
            if(panel.Visibility!=Visibility.Collapsed || pick.Visibility!=Visibility.Visible || app.Suffix()!="zip")throw new Exception("ZIP 기본값");
            var jpg=Path.Combine(root,"여행 사진으로 남긴 마지막 날의 기록과 아주 긴 제목 - 해변과 여름 하늘, 그리고 바다 위에 떠 있는 작은 배.jpeg");
            var webp=Path.Combine(root,"산과 호수.webp");
            var png=Path.Combine(root,"투명.png");
            var bad=Path.Combine(root,"손상.jpg");
            CoverLandscape(jpg);
            // Synthetic 96x60 lossless WebP with a translucent sky, mountains and a boat.
            File.WriteAllBytes(webp,Convert.FromBase64String("UklGRvICAABXRUJQVlA4TOUCAAAvX8AOEM1VICICHgiKDhwJAIAHAAwAAGgABlAAQIECUMAAAAABABYA8A9cAQAAFFAoAACyIAAA"+
                "wAH+JJkkP5NbLPBADJcQCQAAzv9jYDkAAAD8PEAAAACwgABgAGABAAHABQADAJEbAIAAAECAAABwLAAeiOEOGwEAwPl/DnjAD4Dq"+
                "ATADAADAAQAYgIACAAAAAKAgADtAgAIMAIBAMQAAACCAByIBAAAAAHD+AQAAAAAAAAMAAAAAAAAAAAAAAAAAAAAAABgAAAAAAADI"+
                "77/fwe95GK0M5g2jpSCH0VIwZxgtBccwWgomDKMF6mG0wI8bRgu0wmiBkZK0g6klCeySBKxhtEA7jBYYJUkKsiQpmFSSwFGSwIyS"+
                "pKAmSQqmkyTQkiTQ9lXt4DxJUtCWJAUNXxXYfVUgud4Hbdf7wCxJoE+SQM1XpSD7qhScIUkKeiVJwcFXBY6+KqCu90HL9T4wShKw"+
                "SBLIvioFNV+VgrGSpMAmSQrUVwVavirX+6Dueh+YJAnYfVUK2r6qv79vrvfB0fW+AoskKbDHtoA+X5XrfQXZ9b4CkyQBe2yLgl5f"+
                "lbrez8AkSQrssS3A4qsChs/9qVjnAMyxLQpsvioFXZ/7UwLlOocELLEtwO6rAh2f+xNorXNIoC+2RcEIX5WCIescEmjGtoBRviow"+
                "ap1DApXYFgXjfFUKxq1zSCDHtoCByzPtX69vBzBmnUOKbQFjlmcqQO3r9S2DIffzkoBpeaYCnHw/Lwl0LM9UgBke2w48th3Q+3lJ"+
                "4LA8UwEmvJ8XXZ6pAJM9th3YH9sOvJdNASZ9Lxug72UDpnwvm/zYdiD/ef8Ap/z7/2O+Xk8Z7NfrCezX6+kUMGTbb6Dc9hv4obf9"+
                "Bo7bfgP/8e04leCMbb+B2rbfQP9rPZRg1ttxqoHxz89DAZ6fhwL0vtZDDYz+/vnXBr2341SCeV/roQSz3o5TDYy+fF9A6/J9AX2v"+
                "9VADwy/flxb4dQAA"));
            File.WriteAllBytes(png,RepackSample.Image("PNG"));
            File.WriteAllText(bad,"not an image");
            foreach(var mode in new[]{ColorMode.Dark,ColorMode.Light}) {
                app.appearance.Mode=mode;app.appearance.Apply(w);
                var sizes=new[]{new Size(920,740),new Size(920,606),new Size(800,518)};
                var plain=sizes.Select(size=>{Arrange(app,size);return Bounds(w,"ListFrame");}).ToArray();
                var table=(DataGrid)w.FindName("List");
                var width=table.Columns[1].ActualWidth;
                var date=table.Columns[3].ActualWidth;
                app.SetCover(new CoverSource(jpg));
                if(zip.IsChecked!=true || panel.Visibility!=Visibility.Visible || app.Suffix()!="zip")throw new Exception("ZIP 저장");
                Wait(()=>preview.Source!=null);
                var photo=(BitmapSource)preview.Source;
                if(photo.PixelWidth!=512 || photo.PixelHeight!=288)throw new Exception("JPEG 비율");
                for(int i=0;i<sizes.Length;i++) {
                    var size=sizes[i];
                    Save(app,"cover2154-"+size.Width+"x"+size.Height+"-"+mode,size);
                    CheckCoverBounds(w,jpg);
                    if(Bounds(w,"ListFrame").Height!=plain[i].Height || !save.IsEnabled)throw new Exception("목록 높이 변경");
                }
                picture.IsChecked=true;
                if(app.Suffix()!="jpeg")throw new Exception("JPEG 확장자");
                app.SetCover(new CoverSource(png));
                Wait(()=>preview.Source!=null);
                byte[] pixels=new byte[24];
                ((BitmapSource)preview.Source).CopyPixels(pixels,12,0);
                if(app.Suffix()!="png" || pixels[3]!=0 || pixels[16]!=255 || pixels[18]!=30 || pixels[19]!=255)throw new Exception("투명 PNG");
                app.SetCover(new CoverSource(bad));
                Wait(()=>status.ToolTip!=null);
                if(preview.Source!=null || status.Text.Length==0)throw new Exception("손상된 이미지 미리보기");
                app.SetCover(new CoverSource(jpg));
                app.SetCover(new CoverSource(webp));
                if(preview.Source!=null || app.Suffix()!="webp" || !picture.Content.ToString().Contains(".webp"))throw new Exception("이미지 변경");
                Wait(()=>preview.Source!=null);
                var lake=(BitmapSource)preview.Source;
                if(lake.PixelWidth!=96 || lake.PixelHeight!=60)throw new Exception("WebP 크기");
                var sky=new byte[4];
                lake.CopyPixels(new Int32Rect(0,0,1,1),sky,4,0);
                if(!sky.SequenceEqual(new byte[]{250,219,137,200}))throw new Exception("WebP 투명도");
                using(File.Open(webp,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
                Save(app,"cover2154-WebP-"+mode,true);
                CheckCoverBounds(w,webp);
                if(pick.ActualWidth<70 || !save.IsEnabled || save.ActualWidth<100)throw new Exception("최소 창 배치");
                zip.IsChecked=true;
                if(app.Suffix()!="zip" || picture.IsChecked==true)throw new Exception("ZIP으로 변경");
                picture.IsChecked=true;
                ((Button)w.FindName("RemoveCover")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(preview.Source!=null || panel.Visibility!=Visibility.Collapsed || app.Suffix()!="zip")throw new Exception("이미지 해제");
                for(int i=0;i<sizes.Length;i++) {
                    Arrange(app,sizes[i]);
                    if(Bounds(w,"ListFrame")!=plain[i] || plain[i]!=Bounds(w,"BrowserBody") ||
                        table.Columns[1].ActualWidth!=width || table.Columns[3].ActualWidth!=date)throw new Exception("목록 복원");
                }
                app.SetCover(new CoverSource(webp));format.SelectedIndex=1;
                var split=(ComboBox)w.FindName("Split");
                if(pick.Visibility!=Visibility.Visible || panel.Visibility!=Visibility.Visible || app.Suffix()!="7z" ||
                    split.IsEnabled || split.SelectedIndex!=0 || !zip.Content.ToString().Contains(".7z"))throw new Exception("7Z 이미지");
                picture.IsChecked=true;
                if(app.Suffix()!="webp")throw new Exception("7Z 이미지 확장자");
                Wait(()=>preview.Source!=null);
                Arrange(app,sizes[2]);
                CheckCoverBounds(w,webp);
                format.SelectedIndex=2;
                if(panel.Visibility!=Visibility.Collapsed || pick.Visibility!=Visibility.Collapsed)throw new Exception("TAR 이미지 제한");
                format.SelectedIndex=0;
            }
            app.Switch(0);
            Wait(()=>{
                try {using(File.Open(webp,FileMode.Open,FileAccess.ReadWrite,FileShare.None))return true;}
                catch(IOException){return false;}
            });
            Console.WriteLine("이미지 붙이기 및 해제, 교체, ZIP·7Z, 테마와 최소 크기 검사 통과");
            CheckSide(root,jpg,webp,png);
        } finally {Directory.Delete(root,true);}
    }
    static void CheckSide(string root,string jpg,string webp,string png) {
        string folder=Directory.CreateDirectory(Path.Combine(root,"여행 사진")).FullName;
        string text=Path.Combine(root,"일정.txt"),other=Path.Combine(root,"지도.pdf");
        File.WriteAllText(text,"첫날  해변 산책\n둘째 날  요트 체험\n셋째 날  등대 방문\n\n준비물\n카메라, 선크림, 수건\n\n"+String.Concat(Enumerable.Repeat("오전 9시 로비에서 만나요.\n",40)));
        File.WriteAllText(other,"미지원 항목");
        string photo=Path.Combine(root,"바다.jpeg");
        File.Copy(jpg,photo);
        File.Copy(photo,Path.Combine(folder,"여름.jpeg"));
        string plain=Path.Combine(root,"여행 기록.zip"),covered=Path.Combine(root,"표지 포함.7z");
        string bmp=Path.Combine(root,"보트.bmp"),gif=Path.Combine(root,"보트.gif");
        using(var picture=new System.Drawing.Bitmap(photo)){
            picture.Save(bmp,System.Drawing.Imaging.ImageFormat.Bmp);
            picture.Save(gif,System.Drawing.Imaging.ImageFormat.Gif);
        }
        string[] files={folder,text,other,photo,webp,png,bmp,gif,Path.Combine(root,"손상.jpg")};
        Archive.Create(files,plain,1,new Job());
        Archive.CreateCovered(files,covered,1,new Job(),new CoverSource(webp),null,true);
        var app=new App(null,Path.Combine(root,"performance.txt"));
        var w=app.Window;
        var table=(DataGrid)w.FindName("List");
        var tree=(ListBox)w.FindName("FolderTree");
        var image=(Image)w.FindName("SideImage");
        var title=(TextBlock)w.FindName("SideTitle");
        var body=(TextBlock)w.FindName("SideText");
        var panel=(DockPanel)w.FindName("SidePanel");
        Action<string> select=file=>table.SelectedItem=table.Items.Cast<Entry>().Single(x=>x.Name==Path.GetFileName(file));
        app.appearance.Layout=1;app.appearance.Mode=ColorMode.Light;app.appearance.Apply(w);
        app.Open(plain);Wait(()=>table.Items.Count==files.Length);
        Arrange(app,new Size(920,606));
        if(panel.Visibility!=Visibility.Collapsed || tree.ActualHeight!=Bounds(w,"FolderPane").Height)throw new Exception("폴더 영역 복원 "+tree.ActualHeight+" / "+Bounds(w,"FolderPane").Height+" / "+panel.Visibility);
        select(text);select(other);select(photo);
        Wait(()=>image.Source!=null && title.Text=="바다.jpeg");
        Save(app,"side2154-photo-Light");
        var left=Bounds(w,"FolderPane");
        var side=Bounds(w,"SidePanel");
        if(side.Top<Bounds(w,"FolderTree").Bottom || side.Height<left.Height*.35 || side.Height>left.Height*.45 ||
            !side.Contains(Bounds(w,"SideImage")) || image.ActualWidth<140)throw new Exception("왼쪽 이미지 영역");
        select(text);Wait(()=>body.Text.StartsWith("첫날"));
        if(body.Text.Length>513 || image.Source!=null)throw new Exception("짧은 텍스트 미리보기");
        Save(app,"side2154-text-Light",true);
        foreach(var file in new[]{png,bmp,gif,webp}) {
            select(file);
            Wait(()=>image.Source!=null && title.Text==Path.GetFileName(file));
        }
        select(other);
        if(panel.Visibility!=Visibility.Collapsed || image.Source!=null)throw new Exception("미지원 항목 전환");
        app.Open(covered);Wait(()=>title.Text=="표지 이미지" && image.Source!=null);
        app.appearance.Layout=2;app.appearance.Mode=ColorMode.Dark;app.appearance.Apply(w);app.ApplyFileLayout();
        Save(app,"side2154-cover-Dark",true);
        var cached=image.Source;
        if(!Bounds(w,"SidePanel").Contains(Bounds(w,"SideImage")) || tree.ActualHeight<84)throw new Exception("최소 창 표지");
        select(photo);Wait(()=>image.Source!=null && title.Text=="바다.jpeg");
        Save(app,"side2154-photo-Dark",true);
        select("손상.jpg");Wait(()=>title.Text=="표지 이미지" && image.Source==cached);
        select(other);Wait(()=>title.Text=="표지 이미지" && image.Source!=null);
        tree.SelectedIndex=1;
        Wait(()=>table.Items.Count==1 && title.Text=="표지 이미지");
        select("여름.jpeg");Wait(()=>title.Text=="여름.jpeg");
        app.appearance.Layout=0;app.ApplyFileLayout();
        if(panel.Visibility!=Visibility.Collapsed || image.Source!=null)throw new Exception("목록형 미리보기 해제");
        app.Switch(0);
        string secret=Path.Combine(root,"비밀번호.zip");
        Archive.Create(new[]{text},secret,1,new Job{Secret="test"});
        var locked=Archive.Open(secret,new Job());
        if(locked.CanPreviewSelection(locked.Items.Single()))throw new Exception("암호화 항목은 자동 표시 금지");
        var before=Archive.Open(plain,new Job());
        File.SetLastWriteTimeUtc(plain,DateTime.UtcNow.AddMinutes(-2));
        if(before.SelectionPreview(before.Items.Single(x=>x.Name=="일정.txt"),new Job())!=null)throw new Exception("변경된 원본");
        Console.WriteLine("폴더 아래 사진·텍스트·7Z 표지, 빠른 선택·폴더 전환, 암호화·파일 변경 검사 통과");
    }
    static void CheckEncodings(App app) {
        var root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","preview-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string path=Path.Combine(root,"여행 자료.zip");
            using(var file=new ZipArchive(File.Create(path),ZipArchiveMode.Create,false,Encoding.GetEncoding(932))) {
                foreach(string name in new[]{"旅行のしおり.txt","写真/東京の夜景.jpg","写真/桜並木.jpg","地図/京都の散歩道.pdf","ホテルの予約.txt"}) {
                    using(var stream=file.CreateEntry(name).Open())stream.WriteByte(1);
                }
            }
            var table=(DataGrid)app.Window.FindName("List");
            var label=(TextBlock)app.Window.FindName("EncodingText");
            app.Switch(0);app.Open(path);Wait(()=>((Grid)app.Window.FindName("Work")).Visibility==Visibility.Visible);
            ((Button)app.Window.FindName("ViewMode")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Console.WriteLine("Preview rows="+table.Items.Count+" label="+label.Text);
            if(table.Items.Count!=5)throw new Exception("Preview row count");
            if(!label.Text.Contains("일본어") || !label.Text.Contains("자동"))throw new Exception("Automatic detection");
            table.SelectedIndex=0;
            Save(app,"encoding");
            var menu=app.EncodingMenu();
            var western=menu.Items.OfType<MenuItem>().Single(it=>(int)it.Tag==1252);
            if(!western.IsEnabled)throw new Exception("Preview menu");
            western.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(()=>label.Text.Contains("서유럽"));
            if(((Entry)table.Items[0]).Name=="旅行のしおり.txt")throw new Exception("No refresh");
            var set=app.ChangeEncoding(932);
            Wait(()=>set.IsCompleted);
            if(!set.Result || ((Entry)table.Items[0]).Name!="旅行のしおり.txt" || table.SelectedIndex!=0)
                throw new Exception("Encoding selection");
            var reset=app.ChangeEncoding(0);Wait(()=>reset.IsCompleted);
            if(!reset.Result || !label.Text.Contains("자동"))throw new Exception("Reset auto");
            var nested=(Entry)table.Items[1];
            app.Reveal(nested);
            if(table.SelectedItem!=nested)throw new Exception("Reveal before decoding");
            var manual=app.ChangeEncoding(932);Wait(()=>manual.IsCompleted);
            if(!manual.Result || table.SelectedItem==null || ((Entry)table.SelectedItem).Id!=nested.Id)
                throw new Exception("Folder selection lost on decoding");
            Console.WriteLine("WPF automatic, manual, selection, reset PASS");
        }finally{Directory.Delete(root,true);}
    }
    static void CheckNavigation(App app) {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","nav-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string file=Path.Combine(root,"프로젝트 자료.zip");
            using(var zip=new ZipArchive(File.Create(file),ZipArchiveMode.Create,false,Encoding.UTF8)) {
                foreach(string path in new[]{"기획/디자인/표지.png","기획/디자인/원본/로고.svg","기획/회의록.txt",
                    "문서/회의록.txt","문서/예산.xlsx","문서/","빈 폴더/","읽어주세요.txt",
                    "기획/디자인/원본/첫 번째 작업 폴더 이름이 길어질 때/최종 시안/인쇄용/최종.pdf"}) {
                    var entry=zip.CreateEntry(path);
                    if(!path.EndsWith("/"))using(var s=entry.Open())s.WriteByte(7);
                }
            }
            var w=app.Window;
            var table=(DataGrid)w.FindName("List");
            var box=(TextBox)w.FindName("Query");
            var crumbs=(StackPanel)w.FindName("Crumbs");
            Func<string,Entry> find=name=>table.Items.Cast<Entry>().Single(e=>e.Name==name);
            Action<string> click=name=>((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.Switch(0);app.Open(file);
            Wait(()=>((Grid)w.FindName("Work")).Visibility==Visibility.Visible);
            if(table.Items.Count!=4 || ((Button)w.FindName("UpFolder")).IsEnabled || table.Columns[4].Visibility!=Visibility.Collapsed)
                throw new Exception("Unexpected root");
            var a=Archive.Open(file,new Job());
            var virtualDir=find("기획");
            if(!virtualDir.ImplicitFolder || find("문서").ImplicitFolder || !a.Expand(new[]{find("문서")}).SequenceEqual(new uint[]{3,4,5}))
                throw new Exception("Directory metadata");
            var ids=a.Expand(new[]{virtualDir,a.Items[0]});
            if(!ids.SequenceEqual(new uint[]{0,1,2,8}))throw new Exception("Implicit expansion");
            var output=a.Extract(Path.Combine(root,"선택"),ids,new Job());
            if(Directory.GetFiles(output,"*",SearchOption.AllDirectories).Length!=4 ||
                !File.Exists(Path.Combine(output,@"기획\디자인\원본\로고.svg")) || Directory.Exists(Path.Combine(output,"문서")))
                throw new Exception("Selected folder extraction");
            Save(app,"root22");
            foreach(var mode in new[]{ColorMode.Light,ColorMode.Dark}) {
                new Theme{Mode=mode}.Apply(w);
                Save(app,mode==ColorMode.Light?"repack-list-light":"repack-list-dark",true);
                var repack=(Button)w.FindName("Repack");
                var search=(TextBox)w.FindName("Query");
                if(repack.ActualWidth<83 || repack.TranslatePoint(new Point(repack.ActualWidth,0),w.Content as UIElement).X>=
                    search.TranslatePoint(new Point(0,0),w.Content as UIElement).X)
                    throw new Exception("다시 압축 버튼 공간 부족");
            }
            app.appearance.Apply(w);
            app.OpenRow(find("빈 폴더"));
            if(table.Items.Count!=0 || ((TextBlock)w.FindName("Empty")).Text!="빈 폴더입니다.")throw new Exception("Empty folder");
            click("UpFolder");
            if(table.SelectedItem==null || ((Entry)table.SelectedItem).Name!="빈 폴더")throw new Exception("Reselect previous folder");
            app.OpenRow(find("기획"));app.OpenRow(find("디자인"));
            if(table.Items.Count!=2 || (string)crumbs.ToolTip!=@"기획\디자인")throw new Exception("Enter folder");
            Save(app,"folders22");
            new Theme{Mode=ColorMode.Dark,Hex="#5097ED"}.Apply(w);
            Save(app,"folders22-dark");
            app.appearance.Apply(w);
            box.Text="회의록";
            if(table.Items.Count!=2 || table.Columns[4].Visibility!=Visibility.Visible)throw new Exception("Global search");
            Save(app,"search22",true);
            click("ClearQuery");
            if(table.Items.Count!=2 || find("표지.png")==null)throw new Exception("Restore after search");
            box.Text="최종.pdf";
            var target=find("최종.pdf");
            app.Reveal(target);
            if(box.Text!="" || table.SelectedItem!=target || table.Items.Count!=1)
                throw new Exception("Reveal file");
            Save(app,"deep22",true);
            if(crumbs.Children.OfType<Button>().Count()!=3)throw new Exception("Deep path");
            crumbs.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if((string)crumbs.ToolTip!=@"기획\디자인\원본")throw new Exception("Jump to ancestor");
            click("ViewMode");
            if(table.Items.Count!=9 || table.Columns[4].Visibility!=Visibility.Visible)throw new Exception("Flat view");
            click("ViewMode");
            if(table.Items.Count!=2 || (string)crumbs.ToolTip!=@"기획\디자인\원본")throw new Exception("Return from flat view");
            click("ArchiveRoot");
            if(table.Items.Count!=4)throw new Exception("Jump to root");
            app.Switch(2);
            if(((DockPanel)w.FindName("Navigation")).Visibility!=Visibility.Collapsed || table.Columns[4].Visibility!=Visibility.Visible)
                throw new Exception("Compose after navigation");
            Console.WriteLine("Implicit, explicit, empty, nested folders, selected extraction, search and flat view PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckPreview(App app) {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","viewer-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string inner=Path.Combine(root,"회의 자료.7z"),outer=Path.Combine(root,"주간 보고.zip");
            var report=Path.Combine(root,"작업 메모.txt");
            File.WriteAllText(report,"모아집 2.3   /   작업 메모\r\n\r\n01   압축 파일 안에서 사진 확인하기\r\n02   필요한 문서만 골라 풀기\r\n03   바깥 압축 파일로 돌아가기");
            var pic=Path.Combine(root,"폴더 화면.png");File.Copy("build/root22.png",pic);
            var other=Path.Combine(root,"다크 모드.png");File.Copy("build/folders22-dark.png",other);
            Archive.Create(new[]{report,pic,other},inner,1,new Job());
            Archive.Create(new[]{inner,report},outer,1,new Job());
            var w=app.Window;
            var table=(DataGrid)w.FindName("List");
            var query=(TextBox)w.FindName("Query");
            var pane=(Grid)w.FindName("PreviewPane");
            var photo=(Image)w.FindName("Photo");
            var title=(TextBlock)w.FindName("PreviewTitle");
            var body=(TextBox)w.FindName("DocumentText");
            Func<string,Entry> find=name=>table.Items.Cast<Entry>().Single(x=>x.Name==name);
            Action<string> click=name=>((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.Switch(0);app.Open(outer);
            Wait(()=>table.Items.Count==2);
            query.Text=".7z";
            var target=find("회의 자료.7z");
            Save(app,"outer23");
            var row=(DataGridRow)table.ItemContainerGenerator.ContainerFromItem(target);
            if(row==null)throw new Exception("Missing nested row");
            table.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){
                RoutedEvent=Control.MouseDoubleClickEvent,Source=row});
            Wait(()=>table.Items.Count==3);
            Save(app,"inside23");
            if(((Button)app.Window.FindName("EditAdd")).IsEnabled)throw new Exception("Nested editing");
            string extracted=Directory.CreateDirectory(Path.Combine(root,"꺼낸 파일")).FullName;
            var nestedDrop=app.ExtractDrop(app.BeginDrop(new[]{find("작업 메모.txt")}),extracted);
            Wait(()=>nestedDrop.IsCompleted);
            if(!nestedDrop.Result || File.ReadAllText(Path.Combine(extracted,"작업 메모.txt"))!=File.ReadAllText(report))
                throw new Exception("Drag file from nested archive");
            app.OpenRow(find("작업 메모.txt"));
            Wait(()=>pane.IsVisible || pane.Visibility==Visibility.Visible);
            if(!body.Text.Contains("작업 메모") || !((Button)w.FindName("Selected")).IsEnabled)throw new Exception("Preview text");
            Save(app,"document23");
            if(body.ActualHeight<200)throw new Exception("Preview text clipped");
            click("ExitPreview");
            var first=table.Items.Cast<Entry>().First(x=>x.Name.EndsWith(".png"));
            table.SelectedItem=first;
            click("PreviewItem");
            Wait(()=>photo.Source!=null);
            Save(app,"image23",true);
            if(photo.Width<300 || photo.Width>800)throw new Exception("Preview fit");
            double width=photo.Width;click("Larger");
            if(photo.Width<=width)throw new Exception("Zoom");
            click("NextItem");
            Wait(()=>title.Text!=first.Name);
            click("PreviousItem");
            Wait(()=>title.Text==first.Name);
            click("ExitPreview");
            if(photo.Source!=null || body.Text!="")throw new Exception("Preview cleanup");
            click("OuterArchive");
            if(query.Text!=".7z" || table.SelectedItem!=target || table.Items.Count!=1)throw new Exception("Outer restoration");
            query.Clear();
            app.OpenRow(find("작업 메모.txt"));
            Wait(()=>body.Text.Contains("작업 메모"));
            app.Switch(0);
            if(pane.Visibility==Visibility.Visible || body.Text!="")throw new Exception("Home reset");
            Console.WriteLine("Nested browse, preview, zoom, previous/next, outer selection, home PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckLayouts() {
        var root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","view-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string path=Path.Combine(root,"여행 기록.zip");
            using(var zip=new ZipArchive(File.Create(path),ZipArchiveMode.Create,false,Encoding.UTF8)) {
                foreach(string name in new[]{"사진/바다/등대.jpg","사진/풍경.jpg","일정/첫날.txt","예약 자료/","여행 메모.txt",
                    "지도.png","체크리스트.csv","경비 정산.xlsx","일정표.pdf","설정.toml"}) {
                    var entry=zip.CreateEntry(name);
                    entry.LastWriteTime=new DateTimeOffset(2026,10,9,14,20,0,TimeSpan.FromHours(9));
                    if(!name.EndsWith("/"))using(var s=entry.Open()){
                        var bytes=Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat("여행 일정과 준비물\n",name.Length*20)));
                        s.Write(bytes,0,bytes.Length);
                    }
                }
            }
            var config=Path.Combine(root,"appearance.txt");
            File.WriteAllText(config,"1,#007C70,1");
            var theme=Theme.Load(config);
            if(theme.Mode!=ColorMode.Light || theme.Layout!=0 || theme.SystemIcons)throw new Exception("Legacy theme");
            theme.Layout=1;theme.SystemIcons=true;theme.Save(config);
            var app=new App(null,Path.Combine(root,"performance.txt"));
            var w=app.Window;
            var table=(DataGrid)w.FindName("List");
            var tree=(ListBox)w.FindName("FolderTree");
            var box=(TextBox)w.FindName("Query");
            var pane=(DockPanel)w.FindName("Inspector");
            Func<string,Entry> entryByName=name=>table.Items.Cast<Entry>().Single(x=>x.Name==name);
            Func<string,FolderLine> node=name=>tree.Items.Cast<FolderLine>().Single(x=>x.Item.Name==name);
            Action<string> click=name=>((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.Open(path);Wait(()=>table.Items.Count==9);
            if(tree.Items.Count!=4 || tree.SelectedIndex!=0 || table.Columns[5].Visibility!=Visibility.Visible ||
                table.Columns[2].DisplayIndex!=1 || !app.appearance.SystemIcons)throw new Exception("Explorer columns");
            var doc=entryByName("여행 메모.txt");
            if(doc.NativeIcon==null || entryByName("사진").NativeIcon==null || String.IsNullOrWhiteSpace(doc.KindLabel))throw new Exception("System icons");
            table.SelectedItem=doc;
            Save(app,"explorer27");
            if(!((Button)w.FindName("BarEditAdd")).IsEnabled || !((Button)w.FindName("BarEditDelete")).IsEnabled ||
                app.DropFolder((DataGridRow)table.ItemContainerGenerator.ContainerFromItem(entryByName("사진")))!="사진")
                throw new Exception("Edit controls or drop folder");Save(app,"explorer27-small",true);
            if(table.GridLinesVisibility!=DataGridGridLinesVisibility.Vertical || table.RowHeight!=23 ||
               doc.SizeInBytes!=doc.Size.ToString("N0") || entryByName("사진").SizeInBytes!="" ||
               ((ListBoxItem)tree.ItemContainerGenerator.ContainerFromIndex(1)).ActualHeight!=23)
                throw new Exception("Compact tree and file rows");
            foreach(var mode in new[]{ColorMode.Light,ColorMode.Dark}) {
                new Theme{Mode=mode,Layout=1}.Apply(w);
                Save(app,mode==ColorMode.Light?"repack-bar-light":"repack-bar-dark",true);
                var repack=(Button)w.FindName("BarRepack");
                if(!repack.IsEnabled || repack.ActualWidth<52)throw new Exception("다시 압축 도구 공간 부족");
            }
            app.appearance.Density=0;app.appearance.Apply(w);
            if(table.RowHeight!=20)throw new Exception("Explorer spacing");
            app.appearance.Density=1;app.appearance.Apply(w);
            if(((Grid)w.FindName("ArchiveHeader")).Visibility!=Visibility.Visible ||
                ((Border)w.FindName("MainHeader")).Visibility!=Visibility.Collapsed ||
                ((Button)w.FindName("BarSelected")).IsEnabled==false)throw new Exception("Explorer toolbar");
            var barQuery=(TextBox)w.FindName("BarQuery");
            barQuery.SelectedText="메모";
            Wait(()=>table.Items.Count==1 && box.Text=="메모");
            click("BarClearQuery");
            Wait(()=>table.Items.Count==9 && barQuery.Text=="");
            var packed=(MenuItem)app.ColumnMenu().Items[0];
            packed.IsChecked=false;
            packed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            app.ApplyFileLayout();
            if(table.Columns[2].Visibility!=Visibility.Collapsed)throw new Exception("Hide column");
            packed.IsChecked=true;
            packed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if(table.Columns[2].Visibility!=Visibility.Visible)throw new Exception("Restore column");
            double top=table.ColumnHeaderHeight,h=table.RowHeight;
            if(!App.SelectByDrag(true,false,true,new Vector(20,4)) ||
               !App.SelectByDrag(false,false,true,new Vector(1,12)) ||
                App.SelectByDrag(false,true,true,new Vector(1,20)))throw new Exception("Drag decision");
            app.StartBox(new Point(350,top+10*h),false);
            app.MoveBox(new Point(18,top+5.5*h));
            if(table.SelectedItems.Count!=4)throw new Exception("Bottom up marquee");
            Save(app,"range25");
            app.MoveBox(new Point(28,top+7.3*h));
            if(table.SelectedItems.Count!=2)throw new Exception("Shrink marquee");
            app.EndBox();
            app.StartBox(new Point(5,top+1.5*h),true);
            app.MoveBox(new Point(111,top+3.7*h));
            app.EndBox();
            if(table.SelectedItems.Count!=5 || !table.SelectedItems.Contains(doc))throw new Exception("Ctrl marquee");
            app.StartBox(new Point(5,top+3.3*h),false);
            app.MoveBox(new Point(124,top+5.5*h));
            app.EndBox();
            if(table.SelectedItems.Count!=3 || !table.SelectedItems.Contains(doc))throw new Exception("Sweep selection");
            var extracted=Directory.CreateDirectory(Path.Combine(root,"선택 풀기")).FullName;
            var drop=app.ExtractDrop(app.BeginDrop(table.SelectedItems.Cast<Entry>().ToArray()),extracted);
            Wait(()=>drop.IsCompleted);
            if(!drop.Result || Directory.GetFiles(extracted).Length!=3)throw new Exception("Drag marquee selection");
            table.UnselectAll();table.SelectedItem=doc;
            click("BarPreviewItem");
            Wait(()=>((Grid)w.FindName("PreviewPane")).Visibility==Visibility.Visible);
            click("ExitPreview");
            if(((Grid)w.FindName("ArchiveHeader")).Visibility!=Visibility.Visible)throw new Exception("Restore toolbar");
            Console.WriteLine("Marquee up, shrink, Ctrl, sweep, drag selection and preview PASS");
            app.appearance.SystemIcons=false;app.appearance.Apply(w);app.ApplyFileLayout();
            Save(app,"explorer27-moa",true);
            app.appearance.SystemIcons=true;app.appearance.Apply(w);app.ApplyFileLayout();
            var panels=(Grid)w.FindName("FilePanes");
            if(panels.ColumnDefinitions[0].ActualWidth<115 || panels.ColumnDefinitions[4].ActualWidth!=0)throw new Exception("Explorer panes");
            tree.SelectedItem=node("사진");
            if(table.Items.Count!=2 || !entryByName("바다").Folder)throw new Exception("Tree selection");
            app.OpenRow(entryByName("바다"));
            if(tree.SelectedItem!=node("바다") || entryByName("등대.jpg")==null)throw new Exception("Tree sync");
            Save(app,"tree27");
            click("UpFolder");
            if(tree.SelectedItem!=node("사진"))throw new Exception("Up sync");
            var toggle=new Button{DataContext=node("사진")};
            tree.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));
            if(tree.Items.Count!=4 || tree.SelectedItem!=node("사진"))throw new Exception("Collapse node");
            toggle.DataContext=node("사진");
            tree.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));
            if(tree.Items.Count!=5)throw new Exception("Expand node");
            box.Text="메모";
            if(table.Items.Count!=1)throw new Exception("Search in explorer");
            tree.SelectedItem=node("예약 자료");
            if(box.Text!="" || table.Items.Count!=0)throw new Exception("Clear search in empty folder");
            click("ArchiveRoot");
            table.SelectedItem=doc;
            app.appearance.Layout=2;app.appearance.Mode=ColorMode.Dark;app.appearance.Apply(w);app.ApplyFileLayout();
            if(table.SelectedItem!=doc || ((TextBlock)w.FindName("ItemTitle")).Text!=doc.Name || pane.Visibility!=Visibility.Visible)
                throw new Exception("Inspector selection");
            Save(app,"inspector25");Save(app,"inspector25-small",true);
            table.SelectedItems.Add(entryByName("지도.png"));
            if(!((TextBlock)w.FindName("ItemTitle")).Text.Contains("2개"))throw new Exception("Multiple selection");
            app.appearance.Layout=0;app.appearance.SystemIcons=false;app.appearance.Apply(w);app.ApplyFileLayout();
            if(table.RowHeight!=38 || table.SelectedItems.Count!=2 || tree.Items.Count!=0 || pane.Visibility!=Visibility.Collapsed ||
                table.Columns[1].DisplayIndex!=1 || table.Columns[4].DisplayIndex!=4)throw new Exception("Restore original view");
            app.appearance.Layout=1;app.ApplyFileLayout();
            app.Switch(2);
            if(tree.Items.Count!=0 || table.Columns[5].Visibility!=Visibility.Collapsed || table.Columns[2].Visibility!=Visibility.Collapsed)
                throw new Exception("Compose reset");
            Console.WriteLine("Explorer, native icons, folder sync, search, inspector, multiple selection, reset PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckTheme() {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","theme-"+Guid.NewGuid().ToString("N"))).FullName;
        string path=Path.Combine(root,"appearance.txt");
        try {
            foreach(string bad in new[]{"9,#000000,1","2,#0G0000,1","1,ff88f,1","2,123456,-1","1,ffffff,0,2",""}) {
                File.WriteAllText(path,bad);
                if(Theme.Load(path).Mode!=ColorMode.System)throw new Exception("Bad theme accepted");
            }
            var theme=new Theme{Mode=ColorMode.Dark,Hex="#8F44BB",Density=0};
            theme.Save(path);
            var app=new App(null,Path.Combine(root,"performance.txt"));
            var w=app.Window;
            var grid=(DataGrid)w.FindName("List");
            if(app.appearance.Hex!=theme.Hex || grid.RowHeight!=30 || !(bool)w.Resources["DarkMode"])throw new Exception("Reload");
            Save(app,"home20-dark");
            app.Switch(2);app.Receive(new[]{"src","vendor/License.txt"});Save(app,"compose20-dark",true);
            ((Border)w.FindName("Shade")).Visibility=Visibility.Visible;
            ((TextBlock)w.FindName("Pending")).Text="압축하는 중";
            app.ShowFrame(new Moa.Frame{Percent=72,Name="가족 여행\\바닷가.jpg",Format="ZIP",Speed="52.4 MB/s",Remaining="8초",Count="76 / 110개 항목",Volume="310 MB / 429 MB"});
            Save(app,"progress20-dark");
            ((Border)w.FindName("Shade")).Visibility=Visibility.Collapsed;
            foreach(var mode in new[]{ColorMode.Light,ColorMode.Dark})
            foreach(var hex in Theme.Swatches.Concat(new[]{"#000000","#FFFFFF","#FFEE00","#777777","#002200","#00FF00"})) {
                theme.Mode=mode;theme.Hex=hex;theme.Density=2;theme.Apply(w);
                Func<string,Color> c=k=>((SolidColorBrush)w.Resources[k]).Color;
                if(Theme.Contrast(c("OnAccent"),c("Accent"))<4.5 || Theme.Contrast(c("AccentText"),c("Selected"))<4.5 ||
                   Theme.Contrast(c("AccentText"),c("Page"))<4.5 || Theme.Contrast(c("Muted"),c("Selected"))<4.5 || Theme.Contrast(c("Text"),c("Surface"))<4.5 || grid.RowHeight!=46)
                    throw new Exception("Theme contrast "+hex);
            }
            Console.WriteLine("Theme reload, validation, contrast, density PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckBatch(App app) {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","batch-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            var w=app.Window;
            string output=Directory.CreateDirectory(Path.Combine(root,"압축 해제")).FullName;
            string doc=Path.Combine(root,"회의록.txt");
            File.WriteAllText(doc,"data");
            string[] files=new[]{"여행 사진.zip","보관 문서.7z","회의 자료.zip","설계 도면.tar.zst","프로젝트.tar.lz4"}.Select(f=>Path.Combine(root,f)).ToArray();
            foreach(string path in files) {
                if(path==files[2])File.WriteAllText(path,"invalid");
                else Archive.Create(new[]{doc},path,1,new Job());
            }
            app.Switch(0);app.Receive(files);
            app.Receive(new[]{files[0]});
            if(app.queue.Count!=5 || app.queue.Any(r=>r.Icon==null))throw new Exception("Batch input");
            var choice=(ComboBox)w.FindName("BatchMode");
            app.SetBatchPath(output);
            Save(app,"batch19");Save(app,"batch19-small",true);
            var job=app.RunBatch();Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(app.queue.Count(r=>r.State==BatchState.Done)!=4 || app.queue[2].State!=BatchState.Failed ||
                Directory.GetDirectories(output).Length!=4)throw new Exception("Continue after error");
            Save(app,"result19");
            File.Copy(files[0],files[2],true);
            job=app.RunBatch();Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(Directory.GetDirectories(output).Length!=5 || app.queue.Any(x=>x.State!=BatchState.Done))throw new Exception("Retry");
            Save(app,"done19");
            choice.SelectedIndex=1;
            job=app.RunBatch();Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(Directory.GetFiles(output).Length!=5)throw new Exception("Smart batch");
            choice.SelectedIndex=2;
            job=app.RunBatch();Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(Directory.GetFiles(output).Length!=10 || Directory.GetFiles(output).Any(f=>File.ReadAllText(f)!="data"))throw new Exception("Combined");
            choice.SelectedIndex=3;
            job=app.RunBatch();Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(Directory.GetFiles(output).Length!=10 || app.queue.Any(x=>x.State!=BatchState.Done))throw new Exception("Test only");
            choice.SelectedIndex=0;
            job=app.RunBatch();
            ((Button)w.FindName("Cancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
            if(app.queue.Skip(1).Any(x=>x.State!=BatchState.Waiting))throw new Exception("Stop queue");
            app.Switch(2);app.Receive(files);
            if(app.queue.Count!=0 || ((DataGrid)w.FindName("List")).Items.Count!=5)throw new Exception("Compose archives");
            app.Switch(0);
            string sample=Directory.CreateDirectory(Path.Combine(root,"작업")).FullName;
            var text=Path.Combine(sample,"1.txt");
            var image=Path.Combine(sample,"1.png");
            var folder=Directory.CreateDirectory(Path.Combine(sample,"여행.2026")).FullName;
            File.WriteAllText(text,"memo");
            File.WriteAllText(image,"image");
            File.WriteAllText(Path.Combine(folder,"계획.txt"),"folder");
            foreach(string ext in new[]{"zip","7z"}) {
                string dest=Path.Combine(sample,"1."+ext);
                File.WriteAllText(dest,"original");
                job=app.RunSeparate("each"+ext,new[]{text,image,folder});
                Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
                if(app.queue.Count!=3 || app.queue.Any(x=>x.State!=BatchState.Done) || File.ReadAllText(dest)!="original")
                    throw new Exception("Individual pack "+ext);
                string a=Path.Combine(sample,"1 (2)."+ext),b=Path.Combine(sample,"1 (3)."+ext);
                if(Archive.Open(a,new Job()).Items.Single().Name!="1.txt" || Archive.Open(b,new Job()).Items.Single().Name!="1.png" ||
                   !Archive.Open(Path.Combine(sample,"여행.2026."+ext),new Job()).Items.Any(x=>x.Name=="계획.txt"))
                    throw new Exception("Separate output names");
                Save(app,"pack29",true);
                Directory.CreateDirectory(Path.Combine(sample,"1 (2)"));
                job=app.RunSeparate("eachfolder",new[]{a,b});
                Wait(()=>job.IsCompleted);job.GetAwaiter().GetResult();
                if(app.queue.Any(x=>x.State!=BatchState.Done) ||
                   File.ReadAllText(Path.Combine(app.queue[0].Detail,"1.txt"))!="memo" ||
                   File.ReadAllText(Path.Combine(app.queue[1].Detail,"1.png"))!="image" ||
                   !Path.GetFileName(app.queue[0].Detail).StartsWith("1 (2) ("))throw new Exception("Separate folder extract: "+String.Join("; ",app.queue.Select(r=>r.State+" "+r.Detail)));
                app.Switch(0);
            }
            Console.WriteLine("Separate ZIP, 7Z, files and dotted folder, name collisions, separate extraction PASS");
            Console.WriteLine("Batch modes, damaged archive, retry, cancellation, icons and compose PASS");
        }finally {Directory.Delete(root,true);}
    }
    static void CheckStreams(App app) {
        var format=(ComboBox)app.Window.FindName("Format");
        var level=(ComboBox)app.Window.FindName("Level");
        var pass=(PasswordBox)app.Window.FindName("Pass");
        var bundle=(CheckBox)app.Window.FindName("Bundle");
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","ui16-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string doc=Path.Combine(root,"회의 자료.txt");
            File.WriteAllText(doc,"test");
            app.Switch(2);app.Receive(new[]{doc});
            pass.Password="temp";format.SelectedIndex=4;
            if(pass.Password!="" || pass.IsEnabled || level.SelectedIndex!=1 || app.Suffix()!="lz4")
                throw new Exception("LZ4 default");
            bundle.IsChecked=true;
            if(app.Suffix()!="tar.lz4")throw new Exception("TAR option");
            bundle.IsChecked=false;
            app.Receive(new[]{"README.md"});format.SelectedIndex=3;
            if(app.Suffix()!="tar.zst" || level.SelectedIndex!=2 || ((ComboBoxItem)level.Items[0]).IsEnabled)
                throw new Exception("Zstandard bundle");
            Save(app,"create16");
            string path=Path.Combine(root,"자료 모음.tar.zst");
            Archive.Create(new[]{doc,"README.md"},path,5,new Job());
            app.Switch(0);app.Open(path);
            Wait(()=>((TextBlock)app.Window.FindName("Info")).Text.Contains("Rust Zstandard"));
            if(((DataGrid)app.Window.FindName("List")).Items.Count!=2)throw new Exception("Zstandard list");
            Save(app,"read16");
            ((Button)app.Window.FindName("FirstScreen")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(((Border)app.Window.FindName("Start")).Visibility!=Visibility.Visible || !File.Exists(path))
                throw new Exception("Archive home navigation");
            app.Switch(2);format.SelectedIndex=0;
            if(!pass.IsEnabled || !((ComboBoxItem)level.Items[0]).IsEnabled)throw new Exception("Return to ZIP");
            app.Switch(0);
            Console.WriteLine("Zstandard and LZ4 UI defaults, options, list and ZIP restore PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void ToggleDetails(App app) {
        var toggle=(ToggleButton)app.Window.FindName("DetailsToggle");
        toggle.IsChecked=toggle.IsChecked!=true;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    static void CheckHome(App app) {
        var w=app.Window;
        var button=(Button)w.FindName("FirstScreen");
        var actions=(StackPanel)w.FindName("Actions");
        var start=(Border)w.FindName("Start");
        var table=(DataGrid)w.FindName("List");
        var label=(TextBlock)w.FindName("PerfLabel");
        string before=label.Text;
        app.Switch(2);
        Save(app,"new17");
        label.Text="성능 · 사용자 지정";
        Save(app,"narrow17",true);
        if(actions.ActualWidth+1<actions.DesiredSize.Width ||
           button.TranslatePoint(new Point(0,0),actions).X<0 ||
           actions.Children.Cast<FrameworkElement>().Sum(e=>e.DesiredSize.Width)>actions.ActualWidth+1)
            throw new Exception("Header clipped");
        label.Text=before;
        app.Receive(new[]{"README.md"});
        ((PasswordBox)w.FindName("Pass")).Password="not-saved";
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(start.Visibility!=Visibility.Visible || actions.Visibility!=Visibility.Collapsed ||
           table.Items.Count!=0 || ((PasswordBox)w.FindName("Pass")).Password.Length!=0)
            throw new Exception("Compose home navigation");
        app.Switch(2);
        ((Button)w.FindName("Home")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(start.Visibility!=Visibility.Visible)throw new Exception("Logo navigation");
        Console.WriteLine("Compose home button, logo, cleanup and narrow header PASS");
    }
    static void CheckDetails() {
        string root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","details-"+Guid.NewGuid().ToString("N"))).FullName;
        string prefs=Path.Combine(root,"performance.txt");
        try {
            var app=new App(null,prefs);
            app.Switch(2);
            app.Receive(new[]{Directory.CreateDirectory(Path.Combine(root,"여행 사진")).FullName});
            var w=app.Window;
            ((Border)w.FindName("Shade")).Visibility=Visibility.Visible;
            ((Grid)w.FindName("Shell")).IsEnabled=false;
            ((TextBlock)w.FindName("Pending")).Text="압축하는 중";
            var toggle=(ToggleButton)w.FindName("DetailsToggle");
            var panel=(Grid)w.FindName("ProgressDetails");
            var card=(Border)w.FindName("ProgressCard");
            var button=(Button)w.FindName("Cancel");
            var file=(TextBlock)w.FindName("Detail");
            var path=@"여행 사진\원본 보관함\정리한 사진\가족 여행\국내 여행\겨울 여행\강원도\대관령\둘째 날\겨울 풍경.jpg";
            var frame=new Moa.Frame{Percent=85,Volume="712.82 MB / 834.71 MB",Count="4,636 / 4,640개 항목",
                Info="Rust ZIP",Mode="자동   ·   최대 6스레드",Storage="D: (SSD)",Format="ZIP   ·   표준",
                Elapsed="00:00:43",RatioLabel="현재 압축률",Ratio="약 74.2%",Name=path,Speed="16.78 MB/s",Remaining="8초"};
            app.ShowFrame(frame);
            Save(app,"progress17");
            if(toggle.IsChecked==true || panel.Visibility!=Visibility.Collapsed || !file.Text.StartsWith("…") ||
               !file.Text.EndsWith("겨울 풍경.jpg") || (string)file.ToolTip!=path)throw new Exception("Collapsed state or path");
            ToggleDetails(app);
            Save(app,"details17");
            if(panel.Visibility!=Visibility.Visible || card.ActualWidth!=552 || !Performance.ReadDetails(Path.ChangeExtension(prefs,"details")))
                throw new Exception("Expanded state");
            var next=new App(null,prefs);
            if(((ToggleButton)next.Window.FindName("DetailsToggle")).IsChecked!=true)throw new Exception("Reopen");
            frame.Name="기록\\"+new String('가',145)+".zip";
            frame.Mode="사용자 지정   ·   최대 64스레드";
            frame.Storage="C: (NVMe SSD), D: (SSD), E: (HDD)  →  네트워크";
            app.ShowFrame(frame);
            Save(app,"small17",true);
            if(!file.Text.EndsWith(".zip") || card.ActualHeight>515 || button.ActualHeight<37 ||
                ((TextBlock)w.FindName("TaskMode")).ActualHeight>25)throw new Exception("Minimum size");
            ToggleDetails(next);
            if(Performance.ReadDetails(Path.ChangeExtension(prefs,"details")))throw new Exception("Close preference");
            w.Close();next.Window.Close();
            Console.WriteLine("Progress details, local state, long names and minimum window PASS");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckMeter(App app) {
        var ready=new System.Threading.ManualResetEventSlim();
        var test=app.Run("압축 푸는 중",job=>{
            job.Meter.Describe("ZIP",false,768000000,210000000);
            job.Meter.Begin(new Storage{Summary="D: (SSD)"},6,96,"Rust ZIP",Speed.Auto);
            long mb=1024L*1024;
            for(int i=1;i<=6;i++){
                System.Threading.Thread.Sleep(140);
                job.Meter.Record(i*80*mb,768*mb,"여행 사진\\바닷가에서.jpg",i*10);
            }
            ready.Wait(4500);
        },null,_=>{});
        var w=app.Window;
        try {
            Wait(()=>((TextBlock)w.FindName("Percent")).Text=="62%");
            var speed=((TextBlock)w.FindName("Rate")).Text;
            if(!speed.Contains("/s") || !((TextBlock)w.FindName("Eta")).Text.Contains("초"))
                throw new Exception("Meter unavailable");
            Save(app,"transfer17");
        }finally{ready.Set();}
        Wait(()=>test.IsCompleted);
        if(!test.Result || ((Border)w.FindName("Shade")).Visibility==Visibility.Visible)throw new Exception("Meter cleanup");
        ready.Dispose();
        Console.WriteLine("WPF transfer meter and cleanup PASS");
    }
    // Optional end-to-end capture with a real workload and the default policy.
    static void CaptureLiveMeter() {
        string root=Path.Combine(Environment.CurrentDirectory,"build","live-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string prefs=Path.Combine(root,"prefs.txt");
        // Reserve enough time to observe multiple live UI samples on fast hosts.
        new Performance{Mode=Speed.Custom,Threads=2,MemoryMB=128}.Save(prefs);
        var app=new App(null,prefs);
        string source=Directory.CreateDirectory(Path.Combine(root,"측정 자료")).FullName;
        string target=Path.Combine(root,"측정 자료.zip");
        try {
            var data=new byte[2*1024*1024];
            var random=new Random(2026);
            random.NextBytes(data);
            Array.Clear(data,1024*1024,1024*1024);
            for(int i=1;i<=96;i++){
                data[0]=(byte)i;
                File.WriteAllBytes(Path.Combine(source,"기록 "+i.ToString("000")+".bin"),data);
            }
            app.Switch(2);app.Receive(new[]{source});Save(app,"live-start");
            var task=app.Run("압축하는 중",j=>Archive.Create(new[]{source},target,5,j),null,_=>{});
            bool captured=false;
            var limit=DateTime.UtcNow.AddSeconds(90);
            while(!task.IsCompleted && DateTime.UtcNow<limit){
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>System.Threading.Thread.Sleep(10)));
                string speed=((TextBlock)app.Window.FindName("Rate")).Text;
                var percent=((ProgressBar)app.Window.FindName("Progress")).Value;
                if(!captured && !task.IsCompleted && percent>=25 && percent<95 && speed.Contains("/s")){
                    ToggleDetails(app);
                    Save(app,"live17");captured=true;
                    string ratio=((TextBlock)app.Window.FindName("Ratio")).Text;
                    if(!ratio.Contains("%"))throw new Exception("Missing live ratio");
                    Console.WriteLine("Live ratio "+ratio);
                    Console.WriteLine("Live ZIP {0}% {1} {2}",percent,speed,((TextBlock)app.Window.FindName("Eta")).Text);
                }
            }
            if(!task.IsCompleted || !task.Result || !captured)throw new Exception("Live capture");
            var job=new Job{Meter=new Transfer()};
            var a=Archive.Open(target,job);
            a.Extract(null,null,job);
            if(a.Items.Count!=97 || job.Meter.Read().Percent!=100)throw new Exception("Live integrity");
            Console.WriteLine("Live compression and integrity PASS");
        }finally{Directory.Delete(root,true);}
    }
    [STAThread] static int Main(string[] args) {
        try {
            new Application(); System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            if(args.Contains("--live")){CaptureLiveMeter();return 0;}
            var app=new App(null,Path.Combine("build","render-"+Guid.NewGuid().ToString("N"),"performance.txt"));
            Save(app,"home");CheckTheme();CheckHome(app);CheckBatch(app);CheckDetails();CheckStreams(app);CheckCover(app);
            app.Switch(2);app.Receive(new[]{"src","vendor/License.txt"});Save(app,"create");
            string example=Path.Combine("build",Guid.NewGuid().ToString("N")+".zip");
            Archive.Create(new[]{"vendor/License.txt","README.md"},example,1,new Job());
            app.Switch(0);app.Open(example);
            var until=DateTime.UtcNow.AddSeconds(6);
            while(DateTime.UtcNow<until && ((Grid)app.Window.FindName("Work")).Visibility!=Visibility.Visible)
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>System.Threading.Thread.Sleep(5)));
            ((DataGrid)app.Window.FindName("List")).SelectedIndex=1;
            Console.WriteLine("Selection: "+((DataGrid)app.Window.FindName("List")).SelectedItems.Count+" Button: "+((Button)app.Window.FindName("Selected")).IsEnabled);
            Save(app,"read");Save(app,"read18-small",true);
            var smart=(Button)app.Window.FindName("Smart");
            var test=(Button)app.Window.FindName("Test");
            if(!smart.IsEnabled || test.ActualWidth<116 || smart.ActualWidth<100)throw new Exception("Smart button clipped");
            if(!((TextBlock)app.Window.FindName("Info")).Text.Contains("Rust ZIP"))return 4;
            File.Delete(example);
            if(((DataGrid)app.Window.FindName("List")).Items.Count!=2) return 2;
            ((TextBox)app.Window.FindName("Query")).Text=".txt";
            if(((DataGrid)app.Window.FindName("List")).Items.Count!=1)return 3;
            CheckMeter(app);CheckEncodings(app);CheckNavigation(app);CheckPreview(app);CheckLayouts();return 0;
        } catch(Exception e){Console.WriteLine(e);return 1;}
    }
}

