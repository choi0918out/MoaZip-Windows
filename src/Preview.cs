using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Moa {
    internal enum PreviewKind { None, Text, Photo, Archive }

    internal sealed class PreviewData {
        internal BitmapSource Picture;
        internal string Body,Details;
        internal static PreviewKind Kind(Entry item) {
            if(item==null || item.Folder)return PreviewKind.None;
            switch(Path.GetExtension(item.Name).ToLowerInvariant()) {
                case ".jpg":case ".jpeg":case ".png":case ".bmp":case ".gif":
                    return PreviewKind.Photo;
                case ".txt":case ".md":case ".log":case ".ini":case ".csv":case ".tsv":
                case ".json":case ".xml":case ".html":case ".htm":case ".css":
                case ".yaml":case ".yml":case ".toml":case ".srt":case ".ass":
                case ".rs":case ".cs":case ".js":case ".py":case ".cpp":case ".h":
                    return PreviewKind.Text;
                case ".zip":case ".7z":case ".rar":case ".tar":case ".gz":case ".tgz":
                case ".bz2":case ".xz":case ".jar":case ".zipx":case ".cab":case ".iso":
                case ".epub":case ".apk":
                    return PreviewKind.Archive;
                default:return PreviewKind.None;
            }
        }
        internal static void Check(Entry item) {
            var kind=Kind(item);
            if(kind==PreviewKind.None)throw new InvalidDataException("미리보기를 지원하지 않는 형식입니다.");
            int limit=kind==PreviewKind.Photo?32:kind==PreviewKind.Text?2:64;
            if(item.Size<0 || item.Size>limit*1024*1024)
                throw new IOException("크기를 알 수 없거나 미리보기 한도("+limit+" MB)를 넘습니다. 선택 풀기를 이용하세요.");
        }
        internal static PreviewData Decode(Entry item,byte[] data) {
            Check(item);
            if(Kind(item)==PreviewKind.Text) {
                Encoding enc=new UTF8Encoding(false,true);
                int skip=0;
                if(data.Length>=2 && data[0]==255 && data[1]==254){enc=new UnicodeEncoding(false,true,true);skip=2;}
                else if(data.Length>=2 && data[0]==254 && data[1]==255){enc=new UnicodeEncoding(true,true,true);skip=2;}
                else if(data.Length>=3 && data[0]==239 && data[1]==187 && data[2]==191)skip=3;
                string body;
                try {body=enc.GetString(data,skip,data.Length-skip);}
                catch(DecoderFallbackException) {
                    if(skip>0)throw;
                    enc=Encoding.GetEncoding(949,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                    body=enc.GetString(data);
                }
                if(body.IndexOf('\0')>=0)throw new InvalidDataException("텍스트로 표시할 수 없는 데이터입니다.");
                return new PreviewData{Body=body,Details=(enc.CodePage==949?"한국어 (CP949)":enc.WebName.ToUpperInvariant())};
            }
            using(var src=new MemoryStream(data,false)) {
                const BitmapCreateOptions opt=BitmapCreateOptions.IgnoreColorProfile;
                const BitmapCacheOption cache=BitmapCacheOption.None;
                BitmapDecoder decoder;
                switch(Path.GetExtension(item.Name).ToLowerInvariant()) {
                    case ".png":decoder=new PngBitmapDecoder(src,opt,cache);break;
                    case ".jpg":case ".jpeg":decoder=new JpegBitmapDecoder(src,opt,cache);break;
                    case ".bmp":decoder=new BmpBitmapDecoder(src,opt,cache);break;
                    case ".gif":decoder=new GifBitmapDecoder(src,opt,cache);break;
                    default:throw new InvalidDataException("지원하지 않는 그림 형식입니다.");
                }
                var frame=decoder.Frames[0];
                int width=frame.PixelWidth,height=frame.PixelHeight;
                if(width<1 || height<1 || width>16384 || height>16384 || (long)width*height>24000000)
                    throw new InvalidDataException("이미지가 너무 큽니다. 선택 풀기를 이용하세요.");
                var copy=new WriteableBitmap(frame);
                copy.Freeze();
                return new PreviewData{Picture=copy,Details=width+" × "+height+" px"};
            }
        }
    }
    public partial class Archive {
        PreviewData cachedCover;
        internal bool CanPreviewSelection(Entry item) {
            if(item==null || item.Folder || item.Encrypted || protectedHeader || embedded!=null ||
               Volumes.First(FileName) || item.Size<=0 || item.Packed>32L*1024*1024)return false;
            var kind=PreviewData.Kind(item);
            if(kind==PreviewKind.Text)return item.Size<=2L*1024*1024;
            return item.Size<=32L*1024*1024 && (kind==PreviewKind.Photo ||
                item.Name.EndsWith(".webp",StringComparison.OrdinalIgnoreCase));
        }
        internal PreviewData SelectionPreview(Entry item,Job job) {
            job.Token.ThrowIfCancellationRequested();
            if(item!=null && !CanPreviewSelection(item))return null;
            // Solid archives may have to decode all preceding entries to reach one file.
            if(item!=null && !(UsesRust?Codec==0:format==1)) {
                long remaining=32L*1024*1024;
                if(Length>64L*1024*1024)return null;
                foreach(var entry in Items) {
                    job.Token.ThrowIfCancellationRequested();
                    if(entry.Folder)continue;
                    if(entry.Size<0 || entry.Encrypted || (remaining-=entry.Size)<0)return null;
                }
            }
            byte[] bytes;
            string extension;
            CheckParents(Path.GetDirectoryName(FileName));
            NoLink(FileName);
            using(var file=File.OpenRead(FileName)) {
                if(!sourceIdentity.Same(file.SafeFileHandle) || file.Length!=Length || stamp!=File.GetLastWriteTimeUtc(FileName))
                    return null;
                if(item==null) {
                    if(imageKind==null || imageStart<=0 || imageStart>32L*1024*1024)return null;
                    if(cachedCover!=null)return cachedCover;
                    extension="."+imageKind.ToLowerInvariant();
                    bytes=new byte[(int)imageStart];
                    int used=0;
                    while(used<bytes.Length) {
                        job.Token.ThrowIfCancellationRequested();
                        int n=file.Read(bytes,used,Math.Min(bytes.Length-used,65536));
                        if(n==0)throw new EndOfStreamException();
                        used+=n;
                    }
                } else {
                    extension=Path.GetExtension(item.Name).ToLowerInvariant();
                    // WithReader refreshes format and cover metadata. Keep that state private.
                    bytes=((Archive)MemberwiseClone()).PreviewBytes(item,job);
                }
            }
            job.Token.ThrowIfCancellationRequested();
            if(CoverSource.ImageKind(extension)!=null) {
                var picture=App.CoverBitmap(RustZip.PreviewImage(extension,bytes,job));
                picture.Freeze();
                var result=new PreviewData{Picture=picture};
                if(item==null)cachedCover=result;
                return result;
            }
            var data=PreviewData.Decode(item,bytes);
            if(data.Body!=null && data.Body.Length>512)data.Body=data.Body.Substring(0,512)+"…";
            return data;
        }
    }
    internal partial class Prompt {
        internal static PasswordChoice InnerPassword(Window owner,string name,bool retry) {
            var p=new Prompt(owner,"내부 압축 파일 비밀번호","열기");
            p.Note(name);
            p.Note(retry?"비밀번호가 맞지 않거나 파일이 손상되었습니다. 다시 입력하세요.":
                "안쪽 압축 파일의 비밀번호를 입력하세요. 이 비밀번호는 보관함에 저장되지 않습니다.");
            var input=new PasswordBox{Margin=new Thickness(0,10,0,0)};
            p.body.Children.Add(input);
            p.win.Loaded+=delegate{input.Focus();};
            return p.Show(()=>input.Password.Length>0,true)?new PasswordChoice{Value=input.Password}:null;
        }
    }
    internal partial class App {
        sealed class ContainerState {
            internal Archive Source;
            internal ArchiveFolder Root,Folder;
            internal string Password,Query;
            internal bool Flat;
            internal Entry Child;
        }
        readonly Stack<ContainerState> containers=new Stack<ContainerState>();
        Entry previewItem;
        List<Entry> previewList;
        int previewIndex;
        double zoom;
        bool fit;
        Archive sideSource;
        Entry sideItem;
        CancellationTokenSource sideLoad;
        Task sideWork=Task.CompletedTask;
        GridLength sideHeight=new GridLength(2,GridUnitType.Star);
        void ShowSide(PreviewData data,Entry item,bool keepSpace=false) {
            bool show=data!=null || keepSpace;
            var row=C<Grid>("FolderPane").RowDefinitions[2];
            if(!show && row.Height.IsStar)sideHeight=row.Height;
            if(show!=row.Height.IsStar)row.Height=show?sideHeight:new GridLength(0);
            row.MinHeight=show?80:0;
            Visible("SideGrip",show);
            Visible("SidePanel",show);
            Text("SideTitle").Text=data==null?"":item==null?"표지 이미지":item.Name;
            Text("SideTitle").ToolTip=data==null?null:item==null?"압축 파일에 붙은 이미지":item.Relative;
            C<Image>("SideImage").Source=data==null?null:data.Picture;
            Text("SideText").Text=data==null?"":data.Body??"";
        }
        void StopSide(bool keepSpace=false) {
            if(sideLoad!=null)sideLoad.Cancel();
            if(sideSource!=null)ShowSide(null,null,keepSpace);
            sideSource=null;sideItem=null;
        }
        void RefreshSide() {
            var source=mode==1 && appliedLayout>0 && !closing && active==null && previewItem==null?archive:null;
            var item=table.SelectedItems.Count==1?table.SelectedItem as Entry:null;
            if(source==null || !source.CanPreviewSelection(item))item=null;
            if(item==null && source!=null && source.CoverImage==null)source=null;
            if(source==sideSource && item==sideItem)return;
            // A fast startup open can finish before Application.Run installs the WPF context.
            if(source!=null && SynchronizationContext.Current==null) {
                Window.Dispatcher.BeginInvoke(new Action(RefreshSide));
                return;
            }
            StopSide(source==sideSource && C<DockPanel>("SidePanel").Visibility==Visibility.Visible);
            if(source==null)return;
            sideSource=source;sideItem=item;
            sideLoad=new CancellationTokenSource();
            sideWork=LoadSide(source,item,sideLoad,sideWork);
        }
        async Task LoadSide(Archive source,Entry item,CancellationTokenSource pending,Task previous) {
            using(pending)try {
                await previous;
                await Task.Delay(180,pending.Token);
                var job=new Job{Token=pending.Token};
                PreviewData data=null;
                if(item!=null)try {
                    data=await Task.Run(()=>source.SelectionPreview(item,job),pending.Token);
                } catch(Exception) {pending.Token.ThrowIfCancellationRequested();}
                if(data==null && source.CoverImage!=null) {
                    item=null;
                    data=await Task.Run(()=>source.SelectionPreview(null,job),pending.Token);
                }
                if(!pending.IsCancellationRequested && sideLoad==pending)ShowSide(data,item);
            } catch(OperationCanceledException) {
            } catch(Exception) {
                // A passive preview must never ask for a password or interrupt navigation.
                if(!pending.IsCancellationRequested && sideLoad==pending)ShowSide(null,null);
            } finally {
                if(sideLoad==pending)sideLoad=null;
            }
        }
        void SetupPreview() {
            Window.Closed+=delegate{closing=true;StopSide();};
            On("PreviewItem",()=>OpenPreview(table.SelectedItem as Entry));
            On("OuterArchive",ReturnOutside);
            On("ExitPreview",()=>ClosePreview(true));
            On("PreviousItem",()=>MovePreview(-1));
            On("NextItem",()=>MovePreview(1));
            On("SavePreview",()=>Extract(true,false,previewItem));
            On("FitPhoto",()=>SetZoom(0));
            On("ActualSize",()=>SetZoom(1));
            On("Smaller",()=>SetZoom(zoom/1.25));
            On("Larger",()=>SetZoom(zoom*1.25));
            var scroll=C<ScrollViewer>("PictureScroll");
            scroll.SizeChanged+=delegate{if(fit)SetZoom(0);};
            scroll.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e){
                if(Keyboard.Modifiers==ModifierKeys.Control){SetZoom(zoom*(e.Delta>0?1.25:.8));e.Handled=true;}
            };
        }
        void SetZoom(double ratio) {
            var photo=C<Image>("Photo");
            var bitmap=photo.Source as BitmapSource;
            if(bitmap==null)return;
            fit=ratio==0;
            var view=C<ScrollViewer>("PictureScroll");
            if(fit)ratio=Math.Min(1,Math.Min((view.ActualWidth-4)/bitmap.PixelWidth,(view.ActualHeight-4)/bitmap.PixelHeight));
            zoom=Math.Min(8,Math.Max(fit?.001:.01,ratio));
            photo.Width=bitmap.PixelWidth*zoom;photo.Height=bitmap.PixelHeight*zoom;
            Btn("ActualSize").Content=zoom.ToString("0.#%").Replace(" ","");
            Btn("Smaller").IsEnabled=zoom>.01;
            Btn("Larger").IsEnabled=zoom<8;
        }
        bool PreviewKey(KeyEventArgs e) {
            if(mode!=1)return false;
            if(previewItem!=null) {
                if(e.Key==Key.Escape || (Keyboard.Modifiers==ModifierKeys.Alt &&
                    (e.SystemKey==Key.Up || e.SystemKey==Key.Left))){ClosePreview(true);return true;}
                if(Keyboard.Modifiers==ModifierKeys.None && !C<TextBox>("DocumentText").IsKeyboardFocusWithin) {
                    if(e.Key==Key.Left || e.Key==Key.Right){MovePreview(e.Key==Key.Left?-1:1);return true;}
                    if(e.Key==Key.Add || e.Key==Key.Subtract){SetZoom(zoom*(e.Key==Key.Add?1.25:.8));return true;}
                }
                if(Keyboard.Modifiers==ModifierKeys.Control && (e.Key==Key.F || e.Key==Key.E))ClosePreview(true);
                else return false;
            }
            if(Keyboard.Modifiers==ModifierKeys.Alt && (e.SystemKey==Key.Left || e.Key==Key.Left) && containers.Count>0){
                ReturnOutside();return true;
            }
            if(!table.IsKeyboardFocusWithin || table.SelectedItems.Count!=1)return false;
            var item=table.SelectedItem as Entry;
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Enter && (Searching || flatList)){
                Reveal(item);return true;
            }
            return e.Key==Key.Space && Keyboard.Modifiers==ModifierKeys.None && PreviewData.Kind(item)!=PreviewKind.None && OpenRow(item);
        }
        void ClosePreview(bool focus) {
            if(previewItem==null)return;
            previewItem=null;previewList=null;fit=false;
            C<Image>("Photo").Source=null;
            C<TextBox>("DocumentText").Clear();
            Text("PreviewTitle").Text="";Text("PreviewTitle").ToolTip=null;
            Visible("PreviewPane",false);
            Visible("FileCommands",true);Visible("TitleBar",true);Visible("BrowserBody",true);
            ArrangeArchiveBar();
            RefreshSide();
            if(focus) {
                table.Focus();
                if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            }
        }
        void MovePreview(int delta) {
            int index=previewIndex+delta;
            if(active==null && previewList!=null && index>=0 && index<previewList.Count)OpenPreview(previewList[index]);
        }
        internal async void OpenPreview(Entry item) {
            if(item==null || active!=null || mode!=1)return;
            var kind=PreviewData.Kind(item);
            if(kind==PreviewKind.None)return;
            if(kind==PreviewKind.Archive && containers.Count>=3){Error("안쪽 압축 파일은 3단계까지 열 수 있습니다. 선택 풀기를 이용하세요.");return;}
            byte[] nested=null;
            PreviewData content=null;
            var source=archive;
            bool ok=await Run("미리보기 읽는 중",job=>{
                PreviewData.Check(item);
                var data=source.PreviewBytes(item,job);
                if(kind==PreviewKind.Archive)nested=data;
                else content=PreviewData.Decode(item,data);
                job.Token.ThrowIfCancellationRequested();
            },secret,p=>secret=p,source.FileName,secret==null && item.Encrypted,null,source.InnerName);
            if(!ok)return;
            if(nested==null) {
                ShowPreview(item,content);
                return;
            }
            Archive inner=null;
            ArchiveFolder index=null;
            await Run("내부 압축 파일 여는 중",job=>{
                inner=source.OpenInside(item,nested,job);
                index=ArchiveFolder.Build(inner,job.Token);
            },null,p=>{
                containers.Push(new ContainerState{Source=source,Root=rootFolder,Folder=currentFolder,
                    Password=secret,Query=query.Text,Flat=flatList,Child=item});
                archive=inner;rootFolder=index;secret=p;Switch(1);
                table.Focus();
            },null,false,null,item.Name);
        }
        void ReturnOutside() {
            if(active!=null || containers.Count==0)return;
            var state=containers.Pop();
            archive=state.Source;secret=state.Password;rootFolder=state.Root;
            Switch(1);
            currentFolder=state.Folder;flatList=state.Flat;
            if(state.Query.Length!=0)query.Text=state.Query;
            else ShowFolder();
            table.SelectedItem=state.Child;table.ScrollIntoView(state.Child);table.Focus();
        }
        void ShowPreview(Entry item,PreviewData data) {
            bool picture=data.Picture!=null;
            if(previewList==null) {
                var kind=PreviewData.Kind(item);
                previewList=table.Items.Cast<Entry>().Where(x=>PreviewData.Kind(x)==kind).ToList();
            }
            previewItem=item;previewIndex=previewList.IndexOf(item);
            table.UnselectAll();table.SelectedItem=item;
            Text("PreviewTitle").Text=item.Name;
            Text("PreviewTitle").ToolTip=item.Relative;
            Text("FileDetails").Text=data.Details+"    ·    "+Entry.Bytes(item.Size);
            Text("ItemNumber").Text=(previewIndex+1)+" / "+previewList.Count;
            Btn("PreviousItem").IsEnabled=previewIndex>0;
            Btn("NextItem").IsEnabled=previewIndex+1<previewList.Count;
            Visible("FileCommands",false);Visible("TitleBar",false);Visible("BrowserBody",false);
            Visible("PreviewPane",true);ArrangeArchiveBar();
            Visible("PictureScroll",picture);Visible("ZoomTools",picture);Visible("DocumentText",!picture);
            C<Image>("Photo").Source=data.Picture;
            var doc=C<TextBox>("DocumentText");
            doc.Text=data.Body??"";doc.ScrollToHome();
            if(picture) {
                SetZoom(0);
                C<ScrollViewer>("PictureScroll").ScrollToHome();
            }
            Btn("ExitPreview").Focus();
        }
    }
}
