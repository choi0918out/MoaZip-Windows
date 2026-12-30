using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Moa {
    // Capture only the actual folder view under the pointer. Do not infer a path
    // from Explorer's window title, foreground tab, search text or clipboard.
    internal sealed class DropLocation {
        [StructLayout(LayoutKind.Sequential)]
        struct Pixel {internal int X,Y;}
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel point);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pixel point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window,uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetClassName(IntPtr window,StringBuilder name,int count);

        [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Services {
            void QueryService(ref Guid service,ref Guid iid,out Browser browser);
        }
        [ComImport,Guid("000214E2-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Browser {
            void GetWindow();void Help();void InsertMenus();void SetMenu();void RemoveMenus();
            void SetStatus();void EnableModeless();void TranslateAccelerator();void Browse();
            void GetStateStream();void GetControlWindow();void SendControlMsg();
            void QueryActiveShellView(out View view);
        }
        [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface View {void GetWindow(out IntPtr handle);}

        readonly Pixel point;
        readonly IntPtr frame,view;
        readonly bool desktop;
        DropLocation(Pixel position,IntPtr top,IntPtr pane,bool onDesktop) {
            point=position;frame=top;view=pane;desktop=onDesktop;
        }
        static string ClassName(IntPtr handle) {
            var name=new StringBuilder(128);
            GetClassName(handle,name,name.Capacity);
            return name.ToString();
        }
        static IntPtr FolderView(Pixel point) {
            for(var h=WindowFromPoint(point);h!=IntPtr.Zero;h=GetAncestor(h,1))
                if(ClassName(h)=="SHELLDLL_DefView")return h;
            return IntPtr.Zero;
        }
        internal static DropLocation Capture() {
            Pixel at;
            return GetCursorPos(out at)?At(at.X,at.Y):null;
        }
        internal static DropLocation At(int x,int y) {
            var at=new Pixel{X=x,Y=y};
            var pane=FolderView(at);
            if(pane==IntPtr.Zero)return null;
            var top=GetAncestor(pane,2);
            string kind=ClassName(top);
            bool desktop=kind=="WorkerW" || kind=="Progman";
            if(!desktop && kind!="CabinetWClass" && kind!="ExploreWClass")return null;
            if(desktop) {
                uint shell,owner;
                GetWindowThreadProcessId(GetShellWindow(),out shell);
                GetWindowThreadProcessId(pane,out owner);
                if(shell==0 || shell!=owner)return null;
            }
            return new DropLocation(at,top,pane,desktop);
        }
        static void Release(object value) {
            if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
        bool Matches(object window) {
            var service=new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iid=typeof(Browser).GUID;
            Browser browser=null;View active=null;
            try {
                ((Services)window).QueryService(ref service,ref iid,out browser);
                browser.QueryActiveShellView(out active);
                IntPtr handle;active.GetWindow(out handle);
                return handle==view;
            } finally {Release(active);Release(browser);}
        }
        string ExplorerDirectory() {
            object shell=null,windows=null;
            try {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                windows=((dynamic)shell).Windows();
                int count=((dynamic)windows).Count;
                for(int i=0;i<count;i++) {
                    object window=null,doc=null,folder=null,self=null;
                    try {
                        window=((dynamic)windows).Item(i);
                        if(window==null || unchecked((uint)((dynamic)window).HWND)!=unchecked((uint)frame.ToInt64()) || !Matches(window))continue;
                        doc=((dynamic)window).Document;
                        folder=((dynamic)doc).Folder;
                        self=((dynamic)folder).Self;
                        if(!(bool)((dynamic)self).IsFileSystem)return null;
                        string path=((dynamic)self).Path;
                        return Matches(window)?path:null;
                    } catch(COMException){} catch(InvalidCastException){} catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
                    finally {Release(self);Release(folder);Release(doc);Release(window);}
                }
                return null;
            } finally {Release(windows);Release(shell);}
        }
        // A folder icon targets that directory rather than the view's background.
        // Unknown items (including shortcuts and virtual locations) require an explicit choice.
        string HitName() {
            var node=AutomationElement.FromPoint(new System.Windows.Point(point.X,point.Y));
            for(int depth=0;node!=null && depth<14;depth++,node=TreeWalker.RawViewWalker.GetParent(node)) {
                var type=node.Current.ControlType;
                if(type==ControlType.ListItem || type==ControlType.DataItem) {
                    string name=node.Current.Name;
                    return String.IsNullOrWhiteSpace(name)?null:name;
                }
                if(type==ControlType.List || type==ControlType.DataGrid)return "";
                if(type==ControlType.Header || type==ControlType.ScrollBar || type==ControlType.TreeItem)return null;
            }
            return null;
        }
        internal static string ResolvePath(string directory,string item) {
            if(String.IsNullOrEmpty(directory) || !Path.IsPathRooted(directory) || !Directory.Exists(directory) || item==null)return null;
            if(item.Length==0)return directory;
            if(item=="." || item==".." || item.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
            string candidate=Archive.SafePath(directory,item);
            return Directory.Exists(candidate)?candidate:null;
        }
        // IShellView.GetWindow must run in an STA. A thread-pool MTA can return
        // RPC_E_CANTCALLOUT_ININPUTSYNCCALL even when Explorer accepted the drop.
        internal async Task<string> ResolveAsync() {
            var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(()=>result.TrySetResult(Resolve())){IsBackground=true,Name="MoaZip folder lookup"};
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return await Task.WhenAny(result.Task,Task.Delay(3000))==result.Task?await result.Task:null;
        }
        string Resolve() {
            try {
                if(FolderView(point)!=view)return null;
                var item=HitName();
                if(item==null)return null;
                string path=desktop?Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory):ExplorerDirectory();
                if(FolderView(point)!=view || HitName()!=item)return null;
                return ResolvePath(path,item);
            } catch(Exception){return null;}
        }
    }
}
