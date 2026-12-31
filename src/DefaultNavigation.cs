using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace Moa {
    // The Win10 Settings UI is optional. Never send keys, move focus or choose an app.
    internal sealed class DefaultNavigation {
        const string FilePage="SettingsPageAppsDefaultsFileExtensionView";
        static int generation;
        internal static void Cancel(){Interlocked.Increment(ref generation);}
        internal static bool FileLink(string id,string name) {
            return id==FilePage || id.StartsWith(FilePage+"_",StringComparison.Ordinal) ||
                name=="파일 형식별 기본 앱 선택" || name=="Choose default apps by file type";
        }
        static bool HasId(string id,string part) {
            return id==part || id.EndsWith("_"+part,StringComparison.Ordinal);
        }
        internal static bool Target(string ext,string name,string id) {
            return Formats.Extensions.Contains(ext) && HasId(id,"ExtensionTextBlock") &&
                String.Equals(name,"."+ext,StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Picker(string id,int labels,int buttons,bool enabled,bool visible) {
            return HasId(id,"currentDefaultButton") && labels==1 && buttons==1 && enabled && visible;
        }
        internal static bool Active(IntPtr window,IntPtr foreground,int ticket,int latest,long elapsed) {
            return window!=IntPtr.Zero && window==foreground && ticket==latest && elapsed<9000;
        }
        // Virtualized lists may expose only the rows in view. Search their sorted range.
        internal static double Next(string ext,string first,string last,double at,ref double low,ref double high) {
            if(at<low || at>high || String.Compare(first,last,StringComparison.OrdinalIgnoreCase)>0)return -1;
            string key="."+ext;
            if(String.Compare(key,first,StringComparison.OrdinalIgnoreCase)<0)high=at;
            else if(String.Compare(key,last,StringComparison.OrdinalIgnoreCase)>0)low=at;
            else return -1;
            if(high-low<0.01)return -1;
            if(at==0 && high==100 && (ext=="zip" || ext=="zipx"))return 100;
            return (low+high)/2;
        }

#if MOAZIP_RELEASE
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd,out int processId);
        static readonly Condition Text=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text);
        static readonly Condition Button=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button);
        readonly Stopwatch timer=Stopwatch.StartNew();
        readonly int ticket=Interlocked.Increment(ref generation);
        readonly IntPtr origin=GetForegroundWindow();
        readonly string ext;
        IntPtr handle;
        int provider;
        internal DefaultNavigation(string format){ext=format;}
        internal void Start() {
            if(origin!=IntPtr.Zero && Formats.Extensions.Contains(ext))
                ThreadPool.QueueUserWorkItem(delegate {
                    try {Navigate();}
                    // Settings can disappear or refuse access at any UIA call. Leave manual guidance in place.
                    catch(Exception e){Trace.WriteLine(e.Message);}
                });
        }
        bool Live() {
            return Active(handle,GetForegroundWindow(),ticket,Volatile.Read(ref generation),timer.ElapsedMilliseconds);
        }
        static bool SystemProcess(int id,string file) {
            using(var process=Process.GetProcessById(id))
                return String.Equals(process.MainModule.FileName,file,StringComparison.OrdinalIgnoreCase);
        }
        static string SettingsPath {
            get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"ImmersiveControlPanel\SystemSettings.exe");}
        }
        AutomationElement Foreground() {
            for(int i=0;i<30;i++) {
                if(ticket!=Volatile.Read(ref generation) || timer.ElapsedMilliseconds>=4000)return null;
                handle=GetForegroundWindow();
                if(handle==origin){Thread.Sleep(100);continue;}
                if(handle==IntPtr.Zero)return null;
                int id;
                GetWindowThreadProcessId(handle,out id);
                if(!SystemProcess(id,Path.Combine(Environment.SystemDirectory,"ApplicationFrameHost.exe")) &&
                    !SystemProcess(id,SettingsPath))return null;
                return AutomationElement.FromHandle(handle);
            }
            return null;
        }
        static T Pattern<T>(AutomationElement e,AutomationPattern pattern) where T:class {
            object value;
            return e.TryGetCurrentPattern(pattern,out value)?value as T:null;
        }
        bool Reveal(AutomationElement e) {
            var scroll=Pattern<ScrollItemPattern>(e,ScrollItemPattern.Pattern);
            if(scroll==null || !Live())return false;
            scroll.ScrollIntoView();
            return true;
        }
        bool OpenList(AutomationElement window) {
            var linkType=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink);
            for(int i=0;i<25 && Live();i++) {
                var links=window.FindAll(TreeScope.Descendants,new OrCondition(linkType,Button)).Cast<AutomationElement>()
                    .Where(e=>FileLink(e.Current.AutomationId,e.Current.Name)).ToArray();
                if(links.Length==0){Thread.Sleep(120);continue;}
                if(links.Length!=1)return false;
                var link=links[0];
                provider=link.Current.ProcessId;
                if(!SystemProcess(provider,SettingsPath) || !link.Current.IsEnabled)return false;
                var open=Pattern<InvokePattern>(link,InvokePattern.Pattern);
                if(open==null || !Live())return false;
                open.Invoke();
                return true;
            }
            return false;
        }
        AutomationElement[] Labels(AutomationElement window) {
            // Read the displayed range in one batch rather than calling into Settings for each property.
            var cache=new CacheRequest();
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            using(cache.Activate())
                return window.FindAll(TreeScope.Descendants,new AndCondition(Text,
                    new PropertyCondition(AutomationElement.ProcessIdProperty,provider))).Cast<AutomationElement>()
                    .Where(e=>HasId(e.Cached.AutomationId,"ExtensionTextBlock")).ToArray();
        }
        void Navigate() {
            var window=Foreground();
            if(window==null || !OpenList(window))return;
            double low=0,high=100;
            for(int i=0;i<35 && Live();i++) {
                Thread.Sleep(145);
                if(!Live())return;
                var labels=Labels(window);
                if(labels.Length==0)continue;
                var matches=labels.Where(e=>Target(ext,e.Cached.Name,e.Cached.AutomationId)).ToArray();
                if(matches.Length>1)return;
                if(matches.Length==1) {
                    var label=matches[0];
                    if(!label.Current.IsOffscreen){OpenPicker(label);return;}
                    var item=label;
                    bool revealed=false;
                    for(int n=0;n<4 && item!=null && item.Current.ProcessId==provider;n++) {
                        if(Reveal(item)){revealed=true;break;}
                        item=TreeWalker.RawViewWalker.GetParent(item);
                    }
                    if(revealed)continue;
                }
                var visible=labels.Where(e=>!e.Cached.IsOffscreen && e.Cached.Name.StartsWith(".",StringComparison.Ordinal)).ToArray();
                if(visible.Length==0)continue;
                bool moved=false;
                var parent=visible[0];
                for(int n=0;n<10 && Live();n++) {
                    parent=TreeWalker.RawViewWalker.GetParent(parent);
                    if(parent==null || parent.Current.ProcessId!=provider)return;
                    var scroll=Pattern<ScrollPattern>(parent,ScrollPattern.Pattern);
                    if(scroll==null || !scroll.Current.VerticallyScrollable)continue;
                    double next=Next(ext,visible.First().Cached.Name,visible.Last().Cached.Name,
                        scroll.Current.VerticalScrollPercent,ref low,ref high);
                    if(next<0 || !Live())return;
                    scroll.SetScrollPercent(ScrollPattern.NoScroll,next);
                    moved=true;
                    break;
                }
                if(!moved)return;
            }
        }
        void OpenPicker(AutomationElement label) {
            var row=label;
            for(int i=0;i<4 && Live();i++) {
                row=TreeWalker.RawViewWalker.GetParent(row);
                if(row==null || row.Current.ProcessId!=provider)return;
                var buttons=row.FindAll(TreeScope.Descendants,Button);
                if(buttons.Count==0)continue;
                if(buttons.Count!=1)return;
                var button=buttons[0];
                var invoke=Pattern<InvokePattern>(button,InvokePattern.Pattern);
                if(invoke==null || button.Current.ProcessId!=provider)return;
                int labels=row.FindAll(TreeScope.Descendants,Text).Cast<AutomationElement>()
                    .Count(e=>HasId(e.Current.AutomationId,"ExtensionTextBlock"));
                if(Picker(button.Current.AutomationId,labels,buttons.Count,button.Current.IsEnabled,!button.Current.IsOffscreen)
                    && !label.Current.IsOffscreen && Target(ext,label.Current.Name,label.Current.AutomationId) && Live())
                    invoke.Invoke();
                return;
            }
        }
#endif
    }
}
