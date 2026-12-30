using System;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace Moa {
    internal enum ColorMode { System, Light, Dark }
    internal sealed class Theme {
        internal static readonly string[] Swatches={"#007C70","#2266CC","#5754D4","#8F44BB","#BE3675","#CF5038","#AC6B12","#308347"};
        internal static readonly string[] Names={"청록","파랑","남보라","보라","장미","산호","호박","초록"};
        internal ColorMode Mode;
        internal string Hex=Swatches[0];
        internal int Density=1;
        internal int Layout; // 0 list, 1 folder tree and detail columns, 2 tree and inspector
        internal bool SystemIcons;
        internal Theme Copy(){return (Theme)MemberwiseClone();}
        internal static string Normalize(string text) {
            text=text.Trim();
            if(text.StartsWith("#"))text=text.Substring(1);
            int value;
            if(text.Length!=6 || !Int32.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out value))return null;
            return "#"+text.ToUpperInvariant();
        }
        internal static Theme Load(string path) {
            try {
                if(File.Exists(path) && new FileInfo(path).Length<80) {
                    string[] fields=File.ReadAllText(path).Trim().Split(',');
                    int mode,density,layout=0;
                    if(fields.Length==5 && (!int.TryParse(fields[3],out layout) || layout<0 || layout>2 ||
                        (fields[4]!="0" && fields[4]!="1")))return new Theme();
                    if((fields.Length==3 || fields.Length==5) && int.TryParse(fields[0],out mode) && mode>=0 && mode<=2 &&
                        Normalize(fields[1])!=null && int.TryParse(fields[2],out density) && density>=0 && density<=2)
                        return new Theme{Mode=(ColorMode)mode,Hex=Normalize(fields[1]),Density=density,Layout=layout,SystemIcons=fields.Length==5 && fields[4]=="1"};
                }
            } catch(IOException){} catch(UnauthorizedAccessException){}
            return new Theme();
        }
        internal void Save(string path) { Performance.WriteSetting(path,(int)Mode+","+Hex+","+Density+","+Layout+","+(SystemIcons?"1":"0")); }
        internal bool Dark {
            get {
                if(Mode!=ColorMode.System)return Mode==ColorMode.Dark;
                try {
                    return Object.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1),0);
                } catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}catch(IOException){}
                return false;
            }
        }
        internal static Color Parse(string hex){return (Color)ColorConverter.ConvertFromString(hex);}
        internal static SolidColorBrush Brush(Color color) {
            var result=new SolidColorBrush(color);result.Freeze();return result;
        }
        internal static Color Mix(Color a,Color b,double t) {
            return Color.FromRgb((byte)Math.Round(a.R+(b.R-a.R)*t),(byte)Math.Round(a.G+(b.G-a.G)*t),(byte)Math.Round(a.B+(b.B-a.B)*t));
        }
        static double Linear(byte channel) {
            double v=channel/255.0;
            return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
        }
        static double Light(Color c){return Linear(c.R)*.2126+Linear(c.G)*.7152+Linear(c.B)*.0722;}
        internal static double Contrast(Color a,Color b) {
            double x=Light(a),y=Light(b);
            return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
        }
        internal static Color Ink(Color background) {
            return Contrast(Colors.White,background)>Contrast(Colors.Black,background)?Colors.White:Colors.Black;
        }
        static Color Adjust(Color chosen,Color background,Color toward,double threshold) {
            for(int i=0;i<=100;i++) {
                Color color=Mix(chosen,toward,i*.01);
                if(Contrast(color,background)>=threshold)return color;
            }
            return toward;
        }
        internal void Apply(Window owner) {
            bool dark=Dark;
            Color page=Parse(dark?"#15191F":"#F4F7F9"),surface=Parse(dark?"#20262E":"#FFFFFF");
            Color accent=Parse(Hex),edge=dark?Colors.White:Colors.Black;
            // The shade used for the selection must also work with secondary labels.
            Color soft=Mix(surface,accent,dark ? .15 : .085),selected=Mix(surface,accent,dark ? .24 : .15);
            Color secondary=Parse(dark?"#B2BFCC":"#506776");
            while(Contrast(selected,secondary)<4.5)selected=Mix(selected,surface,.1);
            Color emphasis=Adjust(accent,dark?Lighter(page,selected):Darker(page,selected),edge,4.55);
            Color primary=Adjust(accent,surface,edge,3.05);
            ResourceDictionary r=owner.Resources;
            Action<string,Color> set=(key,value)=>r[key]=Brush(value);
            Action<string,string,string> pair=(key,light,night)=>set(key,Parse(dark?night:light));
            set("Page",page);set("Surface",surface);
            pair("Text","#1A303D","#EDF2F7");set("Muted",secondary);
            pair("Line","#D9E3E8","#37414D");pair("InputLine","#C2D0D8","#536070");
            pair("Header","#EFF4F6","#2B333E");pair("Rule","#E9EFF2","#303945");
            pair("Thumb","#BBC9D0","#536272");pair("Scrim","#66212E39","#99040910");
            pair("Failure","#AC2828","#FF9898");pair("Warning","#865207","#F4C16A");
            pair("FolderFill","#FFDA80","#815614");
            pair("Secure","#79439C","#D5A3FA");pair("Success","#006552","#78E9BA");
            set("Accent",primary);set("OnAccent",Ink(primary));set("AccentText",emphasis);
            set("Soft",soft);set("Selected",selected);set("AccentLine",Mix(surface,emphasis,.38));
            set("ArtFront",Mix(accent,Colors.White,.15));set("ArtBack",Mix(accent,Colors.Black,.28));
            set("ArtFold",Mix(accent,Colors.White,.65));set("ArtMark",Mix(accent,Colors.Black,.5));
            r["ExplorerRowHeight"]=new[]{20.0,23.0,29.0}[Density];
            r["FileRowHeight"]=new[]{30.0,38.0,46.0}[Density];
            r["DarkMode"]=dark;
            r["FileSymbol"]=r[SystemIcons?"WindowsSymbol":"MoaSymbol"];
            TintTitle(owner,dark);
            foreach(Window dialog in owner.OwnedWindows)TintTitle(dialog,dark);
        }
        static Color Lighter(Color a,Color b){return Light(a)>Light(b)?a:b;}
        static Color Darker(Color a,Color b){return Light(a)<Light(b)?a:b;}
        [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr handle,int attribute,ref int value,int bytes);
        static void TintTitle(Window win,bool dark) {
            IntPtr handle=new WindowInteropHelper(win).Handle;
            if(handle==IntPtr.Zero)return;
            int value=dark?1:0;
            DwmSetWindowAttribute(handle,20,ref value,4);
        }
        internal static void Attach(Window win) {
            win.SetResourceReference(Window.BackgroundProperty,"Page");
            win.SetResourceReference(Window.ForegroundProperty,"Text");
            win.SourceInitialized+=delegate{TintTitle(win,Object.Equals(win.Resources["DarkMode"],true));};
        }
    }
    internal partial class App {
        internal Theme appearance;
        string themePath;
        void InitTheme() {
            themePath=Path.Combine(Path.GetDirectoryName(prefs),"appearance.txt");
            appearance=Theme.Load(themePath);
            Theme.Attach(Window);
            appearance.Apply(Window);
            Window.SourceInitialized+=delegate {
                var source=HwndSource.FromHwnd(new WindowInteropHelper(Window).Handle);
                source.AddHook(OnSystemSetting);
            };
            Window.Activated+=delegate{FollowSystem();};
            On("Preferences",OpenPreferences);
        }
        IntPtr OnSystemSetting(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
            if(msg==0x1A)Window.Dispatcher.BeginInvoke(new Action(FollowSystem));
            return IntPtr.Zero;
        }
        void FollowSystem() {
            if(appearance.Mode==ColorMode.System && !Object.Equals(appearance.Dark,Window.Resources["DarkMode"]))appearance.Apply(Window);
        }
    }
}
