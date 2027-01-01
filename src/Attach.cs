using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Moa {
    internal partial class App {
        internal async void AttachCover() {
            if(mode!=1 || archive==null || !archive.CanAttachCover || active!=null || closing || previewItem!=null)return;
            var source=archive;
            try {
                string path=PickCoverFile();
                if(path==null)return;
                var image=new CoverSource(path);
                RustZip.Thumbnail preview=null;
                if(!await Run("이미지 읽는 중",job=>preview=RustZip.PreviewImage(image,job),null,p=>{}))return;
                if(closing || source!=archive)return;
                string target=Prompt.Attach(Window,source,image,CoverBitmap(preview));
                if(target==null || closing || source!=archive)return;
                if(await Run("이미지 붙이는 중",job=>source.AttachCover(target,image,job),secret,p=>{}))
                    await Browse(target,secret,true);
            } catch(Exception error){if(!closing)Error(error.Message);}
        }
    }
    internal partial class Prompt {
        internal static string Attach(Window owner,Archive source,CoverSource image,ImageSource preview) {
            var p=new Prompt(owner,"이미지 붙이기","새 파일 저장");
            p.win.Width=560;
            p.win.MaxHeight=SystemParameters.WorkArea.Height;
            p.win.Content=null;
            p.win.Content=new ScrollViewer{Content=p.body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            p.body.Children.Add(RepackName(source.FileName));
            p.Note(source.CoverImage==null?"압축 데이터는 그대로 복사합니다. 원본은 변경하지 않습니다.":
                "기존 "+source.CoverImage+" 이미지를 새 이미지로 교체합니다. 원본은 변경하지 않습니다.");
            var panel=new DockPanel();
            var picture=new Image{Source=preview,Stretch=Stretch.Uniform,Height=128,Width=150,Margin=new Thickness(0,0,16,0)};
            DockPanel.SetDock(picture,Dock.Left);panel.Children.Add(picture);
            var settings=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            settings.Children.Add(new TextBlock{Text=Path.GetFileName(image.PathName),ToolTip=image.PathName,
                TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10)});
            var choices=new UniformGrid{Rows=1,Columns=2};
            var style=(Style)owner.Resources["CoverChoice"];
            var archive=new RadioButton{Content="압축 파일 ("+source.CoverExtension+")",IsChecked=true,Style=style,Margin=new Thickness(0,0,4,0)};
            var photo=new RadioButton{Content="이미지 ("+image.Extension+")",Style=style,Margin=new Thickness(4,0,0,0)};
            choices.Children.Add(archive);choices.Children.Add(photo);settings.Children.Add(choices);
            settings.Children.Add(p.Caption("이미지는 암호화되지 않습니다. 사진을 편집하면 압축 데이터가 사라질 수 있습니다."));
            panel.Children.Add(settings);
            p.body.Children.Add(new Border{Child=panel,Padding=new Thickness(12),CornerRadius=new CornerRadius(8),
                Background=p.Tone("Soft"),Margin=new Thickness(0,8,0,0)});
            p.Note("저장 폴더");
            var folder=new TextBox{Text=Path.GetDirectoryName(source.FileName)};
            var browse=ActionButton("찾아보기",delegate{folder.Text=Folders.Pick(p.win,folder.Text)??folder.Text;});
            browse.Margin=new Thickness(8,0,0,0);
            var row=new DockPanel();
            DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(folder);p.body.Children.Add(row);
            p.Note("새 파일 이름");
            var name=new TextBox();
            var ext=new TextBlock{VerticalAlignment=VerticalAlignment.Center,MinWidth=45,Margin=new Thickness(8,0,0,0),FontWeight=FontWeights.SemiBold};
            var output=new DockPanel();
            DockPanel.SetDock(ext,Dock.Right);output.Children.Add(ext);output.Children.Add(name);p.body.Children.Add(output);
            string suggested=null;
            Action suggest=()=>{
                ext.Text=photo.IsChecked==true?image.Extension:source.CoverExtension;
                if(suggested!=null && name.Text!=suggested || !Directory.Exists(folder.Text))return;
                string path=Path.Combine(folder.Text,Archive.Stem(source.FileName)+" (이미지)"+ext.Text);
                name.Text=suggested=Path.GetFileNameWithoutExtension(Archive.Unique(path,false));
            };
            suggest();
            photo.Checked+=delegate{suggest();};archive.Checked+=delegate{suggest();};
            folder.LostFocus+=delegate{suggest();};browse.Click+=delegate{suggest();};
            string target=null;
            p.Show(delegate {
                string stem=name.Text;
                if(stem.EndsWith(ext.Text,StringComparison.OrdinalIgnoreCase))stem=Path.GetFileNameWithoutExtension(stem);
                if(String.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new IOException("새 파일 이름을 확인해 주세요.");
                if(!Directory.Exists(folder.Text))throw new IOException("저장할 폴더를 선택해 주세요.");
                string path=Archive.SafePath(folder.Text,stem+ext.Text);
                if(File.Exists(path) || Directory.Exists(path))throw new IOException("같은 이름의 파일이 있습니다. 새 이름을 선택해 주세요.");
                target=path;return true;
            },true);
            return target;
        }
    }
}
