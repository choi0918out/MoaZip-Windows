using System;
using System.Reflection;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Moa {
    internal partial class App {
        void OpenPreferences() {OpenPreferences(C<UIElement>("UpdateNotice").Visibility==Visibility.Visible?5:0);}
        void OpenPreferences(int page) {
            var original=appearance;
            appearance=original.Copy();
            bool committed=false;
            try {
                var dialog=new Preferences(Window,appearance,themePath,defaults,optionsPath);
                dialog.ConnectUpdates(this);
                if(page==5)Visible("UpdateNotice",false);
                dialog.ViewChanged=ApplyFileLayout;
                if(page!=0)dialog.ShowPage(page);
                dialog.Link("Tune",delegate{
                    string location=archive!=null?archive.FileName:paths.Count>0?paths[0].Source:null;
                    settings=Prompt.Tune(dialog.Host,settings,prefs,location);
                    Text("PerfLabel").Text="성능 · "+settings.Label;
                });
                dialog.Link("Passwords",delegate{Prompt.Manage(dialog.Host,vault);secret=null;});
                dialog.Link("ShellMenu",()=>Prompt.Explorer(dialog.Host,ExplorerMenu.Current()));
                committed=dialog.Host.ShowDialog()==true;
                if(committed) {
                    if(dialog.Pending!=null){FinishUpdate(dialog.Pending);return;}
                    var previous=defaults;
                    defaults=dialog.Options;
                    if(mode==3) {
                        if(ActionIndex==(int)previous.Mode && outputFolder==previous.ExtractFolder &&
                           queue.All(row=>row.State==BatchState.Waiting)) {
                            outputFolder=defaults.ExtractFolder;
                            C<ComboBox>("BatchMode").SelectedIndex=(int)defaults.Mode;
                        }
                        UpdateBatch();
                    }
                }
            } finally {
                if(!committed){appearance=original;original.Apply(Window);ApplyFileLayout();}
            }
        }
    }

    internal sealed partial class Preferences {
        internal readonly Window Host;
        readonly FrameworkElement panel;
        readonly Theme state;
        readonly TextBox hex;
        bool updating;
        readonly Window owner;
        T Find<T>(string name) where T:FrameworkElement {return (T)panel.FindName(name);}
        internal void Link(string name,Action action){
            Find<Button>(name).Click+=delegate {
                try {action();}
                catch(Exception ex){MessageBox.Show(Host,ex.Message,"모아집 설정",MessageBoxButton.OK,MessageBoxImage.Warning);}
            };
        }
        internal Preferences(Window parent,Theme draft,string path,OperationDefaults options,string optionsPath) {
            owner=parent;state=draft;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Preferences.xaml"))
                panel=(FrameworkElement)XamlReader.Load(stream);
            Host=new Window{Title="설정  ·  모아집",Width=Math.Min(780,SystemParameters.WorkArea.Width),
                Height=Math.Min(606,SystemParameters.WorkArea.Height),WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Owner=owner,Resources=owner.Resources,Content=panel,ResizeMode=ResizeMode.NoResize,FontFamily=owner.FontFamily,
                FontSize=14,ShowInTaskbar=false,UseLayoutRounding=true};
            Theme.Attach(Host);
            TextOptions.SetTextFormattingMode(Host,TextFormattingMode.Display);
            hex=Find<TextBox>("Hex");
            string[] titles={"Windows와 동일","밝게","어둡게"};
            string[] spaces={"좁게","보통","넓게"};
            for(int i=0;i<3;i++){
                int index=i;
                var content=new StackPanel();
                content.Children.Add(Preview(index));
                content.Children.Add(new TextBlock{Text=titles[i],HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,7,0,0)});
                Radio("Themes",titles[i],content,()=>{state.Mode=(ColorMode)index;state.Apply(owner);}).Padding=new Thickness(4,10,4,9);
                var line=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                var bars=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
                for(int k=0;k<3;k++) {
                    var bar=new Border{Height=1.5,Width=15,Margin=new Thickness(0,k==0?0:2+i*1.75,0,0)};
                    bar.SetResourceReference(Border.BackgroundProperty,"AccentText");
                    bars.Children.Add(bar);
                }
                line.Children.Add(bars);line.Children.Add(new TextBlock{Text=spaces[i]});
                Radio("Spacing",spaces[i],line,()=>{state.Density=index;state.Apply(owner);}).Height=40;
            }
            for(int i=0;i<Theme.Swatches.Length;i++) {
                string color=Theme.Swatches[i];
                var choice=Radio("Swatches",Theme.Names[i],null,()=>hex.Text=color);
                choice.ToolTip=Theme.Names[i]+"  "+color;
                choice.Background=Theme.Brush(Theme.Parse(color));choice.Foreground=Theme.Brush(Theme.Ink(Theme.Parse(color)));
            }
            Link("Picker",Pick);
            InitFileView();
            InitAssociations();
            InitOperations(options);
            InitUpdates(optionsPath);
            Link("Reset",delegate{
                if(page==5){Find<CheckBox>("AutoUpdate").IsChecked=false;return;}
                if(page==3){state.Layout=0;state.SystemIcons=false;Refresh();return;}
                if(page!=0){SetOptions(new OperationDefaults(),page);return;}
                state.Mode=ColorMode.System;state.Density=1;state.Hex=Theme.Swatches[0];Refresh();});
            Link("SaveTheme",()=>SaveSettings(path,optionsPath));
            hex.TextChanged+=delegate{if(!updating)ChangeColor();};
            Refresh();
        }
        RadioButton Radio(string group,string name,object content,Action select) {
            var button=new RadioButton{GroupName=group,Content=content,Style=(Style)panel.Resources[group=="Swatches"?"Swatch":"Choice"]};
            AutomationProperties.SetName(button,name);
            button.Checked+=delegate{if(!updating)select();};
            Find<Panel>(group).Children.Add(button);
            return button;
        }
        void Select(string name,int index) {
            var items=Find<Panel>(name).Children;
            for(int i=0;i<items.Count;i++)((RadioButton)items[i]).IsChecked=index==i;
        }
        void Refresh() {
            updating=true;
            Select("Layouts",state.Layout);Select("IconChoices",state.SystemIcons?1:0);
            Select("Themes",(int)state.Mode);Select("Spacing",state.Density);
            hex.Text=state.Hex;
            updating=false;
            ChangeColor();
            RefreshFileView();
        }
        void ChangeColor() {
            string value=Theme.Normalize(hex.Text);
            var hint=Find<TextBlock>("ColorHint");
            bool valid=value!=null;
            Find<Button>("SaveTheme").IsEnabled=valid;
            hint.Text=valid?"버튼과 글자의 밝기는 읽기 편하도록 자동 조절됩니다.":"색상 코드는 #007C70처럼 16진수 여섯 자리로 입력하세요.";
            hint.SetResourceReference(TextBlock.ForegroundProperty,valid?"Muted":"Failure");
            int index=Array.IndexOf(Theme.Swatches,value);
            updating=true;Select("Swatches",index);updating=false;
            Find<TextBlock>("ColorName").Text=index>=0?Theme.Names[index]:"사용자 지정";
            if(!valid)return;
            state.Hex=value;
            state.Apply(owner);
        }
        sealed class OwnerHandle : Forms.IWin32Window {public IntPtr Handle {get;set;}}
        void Pick() {
            Color rgb=Theme.Parse(state.Hex);
            using(var dialog=new Forms.ColorDialog{FullOpen=true,Color=System.Drawing.Color.FromArgb(rgb.R,rgb.G,rgb.B)}) {
                if(dialog.ShowDialog(new OwnerHandle{Handle=new WindowInteropHelper(Host).Handle})==Forms.DialogResult.OK)
                    hex.Text=String.Format("#{0:X2}{1:X2}{2:X2}",dialog.Color.R,dialog.Color.G,dialog.Color.B);
            }
        }
        static Grid Preview(int mode) {
            var grid=new Grid{Width=128,Height=65,IsHitTestVisible=false};
            for(int i=0;i<2;i++) {
                if(mode!=0 && mode!=i+1)continue;
                bool night=i==1;
                var area=new Canvas{Width=128,Height=65};
                if(mode==0)area.Clip=new RectangleGeometry(new Rect(64*i,0,64,65));
                grid.Children.Add(area);
                Action<double,double,double,double,double,string> box=(x,y,w,h,r,color)=>{
                    var shape=new Border{Width=w,Height=h,CornerRadius=new CornerRadius(r)};
                    if(color.StartsWith("#"))shape.Background=Theme.Brush(Theme.Parse(color));
                    else shape.SetResourceReference(Border.BackgroundProperty,color);
                    Canvas.SetLeft(shape,x);Canvas.SetTop(shape,y);area.Children.Add(shape);
                };
                box(0,0,128,65,6,night?"#121820":"#DFE6ED");
                box(7,6,114,53,4,night?"#2C3643":"#FFFFFF");
                box(13,12,8,8,2,"Accent");
                box(26,14,23,4,2,night?"#A3AFBD":"#A5B2C0");
                box(91,12,23,8,3,"Accent");
                box(13,25,101,3,1,night?"#475364":"#DCE3EB");
                for(int row=0;row<3;row++) {
                    box(14,33+8*row,5,4,1,"Accent");
                    box(24,33+8*row,44-8*row,4,2,night?"#738397":"#C6D0DC");
                    box(88,33+8*row,24,4,2,night?"#536275":"#DCE3EB");
                }
            }
            return grid;
        }
    }
}
