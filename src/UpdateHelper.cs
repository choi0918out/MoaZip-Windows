using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Moa {
    internal sealed class UpdateHelper : IDisposable {
        internal const string ApplyArg="--apply-update",RestartArg="--update-complete";
        static string Image {get{return Assembly.GetExecutingAssembly().Location;}}
        readonly string directory;
        Process worker;

        // The target never comes from a command line or archive. Bind to the actual creating process.
        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr process,int kind,[Out] IntPtr[] info,int size,out int length);
        static Process Parent() {
            var info=new IntPtr[6];
            int length;
            using(var self=Process.GetCurrentProcess()) {
                if(NtQueryInformationProcess(self.Handle,0,info,6*IntPtr.Size,out length)!=0 || length!=6*IntPtr.Size)
                    throw new InvalidDataException();
                var parent=Process.GetProcessById(info[5].ToInt32());
                if(parent.StartTime>self.StartTime)throw new InvalidDataException();
                return parent;
            }
        }
        static string Validate(string app,string helper) {
            string root=Path.GetDirectoryName(app),dir=Path.GetDirectoryName(helper);
            if(Path.GetFileName(app)!=UpdateFiles.Exe || Path.GetFileName(helper)!=UpdateFiles.Exe ||
                Path.GetDirectoryName(dir)!=Path.GetDirectoryName(root) ||
                !Regex.IsMatch(Path.GetFileName(dir),@"\A\.MoaZip-helper-[a-f0-9]{32}\z") || root==dir)
                throw new InvalidDataException();
            UpdateFiles.Plain(app);UpdateFiles.Plain(helper);
            return root;
        }
        static void DeleteCopy(string directory) {
            try {
                string path=Path.Combine(directory,UpdateFiles.Exe);
                if(File.Exists(path)){UpdateFiles.Plain(path);File.Delete(path);}
                UpdateFiles.Plain(directory);Directory.Delete(directory);
            } catch(Exception) { /* A locked copy can be removed manually. */ }
        }
        UpdateHelper(string dir){directory=dir;}
        internal static UpdateHelper Prepare(byte[] bytes,CancellationToken stop) {
            var root=Path.GetDirectoryName(Image);
            UpdateFiles.Check(root,Release.Current);
            if(Path.GetFileName(Image)!=UpdateFiles.Exe)throw new InvalidDataException(UpdateFiles.LayoutError);
            var helper=new UpdateHelper(UpdateFiles.Fresh(Path.GetDirectoryName(root),"helper"));
            try {
                string exe=Path.Combine(helper.directory,UpdateFiles.Exe);
                File.Copy(Image,exe);
                using(var copy=File.OpenRead(exe))
                using(var current=File.OpenRead(Image)) {
                    if(Release.Hash(copy)!=Release.Hash(current))throw new InvalidDataException();
                    stop.ThrowIfCancellationRequested();
                    helper.worker=Process.Start(new ProcessStartInfo(exe,ApplyArg){WorkingDirectory=helper.directory,
                        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true});
                }
                var pipe=new BinaryWriter(helper.worker.StandardInput.BaseStream);
                pipe.Write(bytes.Length);pipe.Write(bytes);pipe.Flush();
                var ready=helper.worker.StandardOutput.ReadLineAsync();
                if(!ready.Wait(45000,stop) || ready.Result!="READY")
                    throw new InvalidDataException("설치 준비에 실패했습니다. 네트워크와 공식 릴리스의 파일 구성을 확인하세요.");
                return helper;
            } catch {helper.Dispose();throw;}
        }
        internal void Commit() {
            try {worker.StandardInput.BaseStream.WriteByte(1);worker.StandardInput.BaseStream.Flush();}
            finally {worker.Dispose();worker=null;}
        }
        public void Dispose() {
            if(worker!=null) {
                try {worker.StandardInput.Close();worker.WaitForExit(20000);} catch(Exception){}
                worker.Dispose();worker=null;
            }
            DeleteCopy(directory);
        }
        // Restart with no document arguments. The child identifies and cleans up only its own parent.
        static bool Restart(string root) {
            using(var child=Process.Start(new ProcessStartInfo(Path.Combine(root,UpdateFiles.Exe),RestartArg) {
                UseShellExecute=false,WorkingDirectory=root,RedirectStandardOutput=true,CreateNoWindow=true})) {
                bool ready=false;
                try {
                    var result=child.StandardOutput.ReadLineAsync();
                    ready=result.Wait(15000) && result.Result=="STARTED";
                } catch(Exception){}
                if(child.WaitForExit(300))throw new IOException("모아집이 시작 도중 종료되었습니다.");
                return ready;
            }
        }
        internal static void Complete() {
            try {
                var parent=Parent();
                string helper=parent.MainModule.FileName;
                Validate(Image,helper);
                if(FileVersionInfo.GetVersionInfo(helper).ProductName!="모아집")return;
                Console.WriteLine("STARTED");Console.Out.Flush();
                Task.Run(delegate {
                    using(parent)if(parent.WaitForExit(15000))DeleteCopy(Path.GetDirectoryName(helper));
                });
            } catch(Exception){}
        }
        internal static void Run() {
            string stage=null,root=null;
            bool committed=false;
            try {
                using(var parent=Parent()) {
                    string app=parent.MainModule.FileName;
                    root=Validate(app,Image);
                    UpdateFiles.Check(root,Release.Current);
                    using(var copy=File.OpenRead(Image))
                    using(var current=File.OpenRead(app))
                        if(Release.Hash(copy)!=Release.Hash(current))return;
                    var input=new BinaryReader(Console.OpenStandardInput());
                    int length=input.ReadInt32();
                    if(length<=0 || length>Release.ZipLimit)return;
                    byte[] bytes=input.ReadBytes(length);
                    // Re-fetch the signed-channel metadata independently. Never accept a caller-supplied hash.
#if UPDATE_TEST
                    var release=UpdateHost.TestRelease();
#else
                    var release=Release.Check(CancellationToken.None).GetAwaiter().GetResult();
#endif
                    if(!release.Newer)return;
                    stage=UpdateFiles.Fresh(Path.GetDirectoryName(root),"stage");
                    var hashes=UpdateFiles.Unpack(bytes,stage,release);
                    Console.WriteLine("READY");Console.Out.Flush();
                    if(input.ReadByte()!=1 || !parent.WaitForExit(30000))return;
                    committed=true;
                    Func<bool> restart=()=>Restart(root);
#if MOAZIP_RELEASE
                    string home=InstallRecord.Home;
                    if(String.Equals(root,Path.Combine(home,"app"),StringComparison.OrdinalIgnoreCase))
                        restart=()=>InstallRecord.Restart(Microsoft.Win32.Registry.CurrentUser,home,release.Number,hashes,()=>Restart(root));
#endif
                    string backup=UpdateFiles.Apply(root,stage,Release.Current,release.Number,hashes,restart);
#if UPDATE_TEST
                    if(backup!=null)UpdateHost.Trace("backup "+backup);
#else
                    if(backup!=null)MessageBox.Show("다시 시작 확인 또는 정리가 끝나지 않아 이전 폴더를 보존했습니다.\n"+backup,"모아집 업데이트");
#endif
                }
            } catch(Exception ex) {
                if(!committed)return;
#if UPDATE_TEST
                UpdateHost.Trace("failed "+ex.Message);
#else
                MessageBox.Show("업데이트를 적용하지 못했습니다.\n"+ex.Message+"\n"+UpdateFiles.Locked+
                    "\n설정에서 다시 확인하거나 GitHub 릴리스를 이용하세요.","모아집 업데이트",MessageBoxButton.OK,MessageBoxImage.Warning);
#endif
                try {
                    UpdateFiles.Check(root,Release.Current);
                    using(var copy=File.OpenRead(Image))
                    using(var current=File.OpenRead(Path.Combine(root,UpdateFiles.Exe)))
                        if(Release.Hash(copy)==Release.Hash(current))Restart(root);
                } catch(Exception){}
            } finally {
                if(stage!=null && Directory.Exists(stage))UpdateFiles.Clean(stage);
            }
        }
    }
}
