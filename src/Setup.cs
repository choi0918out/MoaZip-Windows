using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace Moa {
    internal sealed class Setup {
        readonly RegistryKey user;
        readonly string home,menu,desktop,temp,tool;
        internal readonly string App,Exe;
        const string Conflict="다른 파일 또는 설치 기록이 있습니다. 기존 항목을 확인하세요.\n";
        const string Changed="설치된 파일이 바뀌었습니다. 개인 파일을 따로 보관하고 원래 파일을 복원하세요.\n";
        const string Link="모아집.lnk";
        internal Setup(RegistryKey user,string home,string menu,string desktop,string temp) {
            this.user=user;this.home=home;this.menu=menu;this.desktop=desktop;this.temp=temp;
            App=Path.Combine(home,"app");
            Exe=Path.Combine(App,UpdateFiles.Exe);
            tool=Path.Combine(home,"Uninstall.exe");
        }
        internal bool Installed {
            get {using(var key=user.OpenSubKey(InstallRecord.Key))return InstallRecord.Owned(key,home);}
        }
        internal bool Desktop {
            get {using(var key=user.OpenSubKey(InstallRecord.Key))return InstallRecord.Owned(key,home) && key.GetValue("DesktopHash")!=null;}
        }
        static string Hash(string path) {
            UpdateFiles.Plain(path);
            using(var f=File.OpenRead(path))return Release.Hash(f);
        }
        static byte[] Resource(Assembly package,string name,string hash) {
            using(var stream=package.GetManifestResourceStream(name))
            using(var output=new MemoryStream()) {
                if(stream==null || stream.Length>Release.ZipLimit || Release.Hash(stream)!=hash)
                    throw new InvalidDataException("설치 파일이 손상되었습니다. 다시 다운로드하세요.");
                stream.Position=0;stream.CopyTo(output);
                return output.ToArray();
            }
        }
        static bool Exists(string path) {
            try {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("연결된 경로는 사용할 수 없습니다.\n"+path);
                return true;
            } catch(FileNotFoundException){return false;}
              catch(DirectoryNotFoundException){return false;}
        }
        static void Folder(string path) {
            if(String.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || path.StartsWith(@"\\"))
                throw new IOException("로컬 사용자 폴더를 확인하세요.");
            string parent=Path.GetDirectoryName(path);
            if(parent!=null)Folder(parent);
            if(!Exists(path))Directory.CreateDirectory(path);
            UpdateFiles.Plain(path);
        }
        [ComImport,Guid("00021401-0000-0000-C000-000000000046")]
        internal class ShellLink {}
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellLinkW {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,IntPtr data,uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder args,int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path,uint reserved);
            void Resolve(IntPtr window,uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
        static void NewLink(string path,string target) {
            var shortcut=(IShellLinkW)new ShellLink();
            try {
                shortcut.SetPath(target);
                shortcut.SetWorkingDirectory(Path.GetDirectoryName(target));
                shortcut.SetDescription("모아집");
                ((IPersistFile)shortcut).Save(path,true);
            } finally {Marshal.FinalReleaseComObject(shortcut);}
        }
        // 파일 이름은 고정하고 직접 만든 바로가기와 해시가 일치할 때만 제거한다.
        void Shortcut(string folder,string name,bool want,Dictionary<string,object> values,Stack<Action> undo,List<string> discard) {
            object digest;
            if(!values.TryGetValue(name,out digest) && !want)return;
            Folder(folder);
            string path=Path.Combine(folder,Link);
            string spare=Path.Combine(folder,".MoaZip-"+Guid.NewGuid().ToString("N")+".lnk");
            values.Remove(name);
            if(Exists(path)) {
                if(digest==null || Hash(path)!=(string)digest) {
                    if(want)throw new IOException(Conflict+path);
                    return;
                }
                if(want){values[name]=digest;return;}
                File.Move(path,spare);
                undo.Push(()=>File.Move(spare,path));
                discard.Add(spare);
            } else if(want) {
                try {
                    NewLink(spare,Exe);
                    values[name]=Hash(spare);
                    File.Move(spare,path);
                    undo.Push(()=>File.Delete(path));
                } finally {if(Exists(spare))File.Delete(spare);}
            }
        }
        void CheckShell() {
            string[] groups={@"Software\MoaZip",@"Software\Classes\*\shell",@"Software\Classes\Directory\shell",
                @"Software\Classes\AllFilesystemObjects\shell"};
            foreach(string group in groups)using(var root=user.OpenSubKey(group)) {
                if(root==null)continue;
                foreach(string name in root.GetSubKeyNames().Where(k=>k=="Capabilities" || k.StartsWith("MoaZip.",StringComparison.OrdinalIgnoreCase)))
                    using(var key=root.OpenSubKey(name))
                        if(key!=null && String.Equals(key.GetValue("MoaZipPath") as string,Exe,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("이 설치본의 파일 연결 또는 탐색기 메뉴가 사용 중입니다. 기본 앱을 변경하고 모아집 설정에서 해당 등록을 해제한 뒤 다시 시도하세요.");
            }
        }
        Dictionary<string,object> Read() {
            using(var key=user.OpenSubKey(InstallRecord.Key)) {
                if(key==null)return null;
                if(!InstallRecord.Owned(key,home) || key.SubKeyCount!=0)throw new IOException(Conflict+InstallRecord.Key);
                return key.GetValueNames().ToDictionary(n=>n,n=>key.GetValue(n,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
            }
        }
        void Write(Dictionary<string,object> values) {
            if(values==null){user.DeleteSubKey(InstallRecord.Key,false);return;}
            using(var key=user.CreateSubKey(InstallRecord.Key)) {
                foreach(string name in new[]{"DesktopHash","StartHash"})
                    if(!values.ContainsKey(name))key.DeleteValue(name,false);
                foreach(var item in values)key.SetValue(item.Key,item.Value);
            }
        }
        static void Verify(string path,Dictionary<string,object> record,Version version) {
            var actual=new Dictionary<string,string>();
            try {UpdateFiles.Check(path,version,true,null,actual);}
            catch(IOException){throw new IOException(UpdateFiles.Locked);}
            if(InstallRecord.Digest(actual)!=(string)record["AppHash"])throw new IOException(Changed+path);
        }
        // 원본은 새 앱, 바로가기와 설치 기록을 모두 배치할 때까지 보존한다.
        internal string Apply(Assembly package,bool remove,bool desktopLink,CancellationToken cancel) {
            using(var mutex=new Mutex(false,@"Local\MoaZip.Setup.1")) {
                try {
                    try {if(!mutex.WaitOne(0))throw new IOException("다른 설치 또는 제거 작업을 먼저 마치세요.");}
                    catch(AbandonedMutexException){}
                    try {return Change(package,remove,desktopLink,cancel);}
                    finally {mutex.ReleaseMutex();}
                } catch(UnauthorizedAccessException){throw new IOException("폴더의 쓰기 권한과 실행 중인 프로그램을 확인하세요.");}
            }
        }
        string Change(Assembly package,bool remove,bool desktopLink,CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            var before=Read();
            if(remove && before==null)throw new IOException("설치 정보를 찾지 못했습니다.");
            if(!remove)Folder(home);
            UpdateFiles.Location(home);
            Version old=null;
            if(before==null) {
                if(Directory.EnumerateFileSystemEntries(home).Any())throw new IOException(Conflict+home);
            } else {
                old=Release.ParseTag("v"+(string)before["DisplayVersion"]);
                if(!remove && old>Release.Current)throw new IOException("더 최신 버전이 설치되어 있습니다.");
                if(Hash(tool)!=(string)before["ToolHash"])throw new IOException(Changed+tool);
                if(remove)CheckShell();
                Verify(App,before,old);
            }
            var undo=new Stack<Action>();
            var discard=new List<string>();
            var values=before==null?new Dictionary<string,object>():new Dictionary<string,object>(before);
            string stage=null,backup=null,spare=null;
            try {
                Dictionary<string,string> hashes=null;
                if(!remove) {
                    byte[] bytes=Resource(package,"MoaZip.zip",Payload.Zip);
                    var release=new Release{Number=Release.Current,Digest=Payload.Zip,Size=bytes.Length};
                    stage=UpdateFiles.Fresh(home,"install");
                    hashes=UpdateFiles.Unpack(bytes,stage,release);
                    spare=Path.Combine(home,Guid.NewGuid().ToString("N")+".tmp");
                    byte[] helper=Resource(package,"Uninstall.exe",Payload.Tool);
                    using(var f=File.Open(spare,FileMode.CreateNew,FileAccess.Write,FileShare.None))f.Write(helper,0,helper.Length);
                    if(Hash(spare)!=Payload.Tool)throw new IOException(Changed+spare);
                    values["MoaZipOwner"]=InstallRecord.Owner;
                    values["InstallLocation"]=home;
                    values["UninstallString"]="\""+tool+"\"";
                    values["DisplayName"]="모아집";
                    values["DisplayIcon"]="\""+Exe+"\",0";
                    values["DisplayVersion"]=Release.Current.ToString(3);
                    values["NoModify"]=values["NoRepair"]=1;
                    values["AppHash"]=InstallRecord.Digest(hashes);
                    values["ToolHash"]=Payload.Tool;
                }
                cancel.ThrowIfCancellationRequested();
                if(before!=null) {
                    backup=Path.Combine(home,".MoaZip-old-"+Guid.NewGuid().ToString("N"));
                    Directory.Move(App,backup);
                    undo.Push(()=>Directory.Move(backup,App));
                    Verify(backup,before,old);
                    // 실행 중인 제거 도구는 임시 폴더로 옮겨 설치 경로를 비운다.
                    string destination=remove?temp:home;
                    Folder(destination);
                    string saved=Path.Combine(destination,"MoaZip-"+Guid.NewGuid().ToString("N")+".tmp");
                    File.Move(tool,saved);
                    undo.Push(()=>File.Move(saved,tool));
                    discard.Add(saved);
                }
                if(!remove) {
                    Directory.Move(stage,App);
                    undo.Push(()=>Directory.Move(App,stage));
                    UpdateFiles.Check(App,Release.Current,true,hashes);
                    File.Move(spare,tool);
                    undo.Push(()=>File.Move(tool,spare));
                }
                Shortcut(menu,"StartHash",!remove,values,undo,discard);
                Shortcut(desktop,"DesktopHash",!remove && desktopLink,values,undo,discard);
                cancel.ThrowIfCancellationRequested();
                undo.Push(()=>Write(before));
                Write(remove?null:values);
            } catch {
                bool failed=false;
                while(undo.Count!=0)try {undo.Pop()();}catch(Exception){failed=true;}
                if(failed)throw new IOException("이전 설치 복원이 완료되지 않았습니다. 백업 폴더를 확인하세요.\n"+home);
                throw;
            } finally {
                if(stage!=null && Directory.Exists(stage))UpdateFiles.Clean(stage);
                if(spare!=null && File.Exists(spare)){UpdateFiles.Plain(spare);File.Delete(spare);}
            }
            var left=new List<string>();
            if(backup!=null && !UpdateFiles.Clean(backup))left.Add(backup);
            foreach(string path in discard)try {
                if(!String.Equals(path,Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase)) {
                    UpdateFiles.Plain(path);File.Delete(path);
                }
            } catch(Exception){if(!remove || Path.GetDirectoryName(path)!=temp)left.Add(path);}
            if(remove)try {Directory.Delete(home);}catch(IOException){}
            return left.Count==0?"":"남은 파일을 확인하세요.\n"+String.Join("\n",left);
        }
    }
}
