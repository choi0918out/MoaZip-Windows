using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Moa {
    internal enum DuplicateAction { Rename, Skip, Replace, Ask }

    // A single extraction publishes only after the codec has verified the entire selection.
    internal sealed class OutputPlan {
        internal DuplicateAction Action=DuplicateAction.Rename;
        internal Func<string,string,DuplicateAction> Choose {get;set;}
        internal HashSet<string> Inputs {get;set;}
        internal int Skipped,Replaced,Renamed;
        int moved;
        internal bool HasPublished {get{return moved>0;}}
        internal string Summary {
            get {
                var parts=new List<string>();
                if(Renamed>0)parts.Add("이름 변경 "+Renamed+"개");
                if(Skipped>0)parts.Add("건너뜀 "+Skipped+"개");
                if(Replaced>0)parts.Add("덮어씀 "+Replaced+"개");
                return String.Join(" · ",parts);
            }
        }
        bool Protected(string path) {
            if(Inputs.Contains(path))return true;
            string ext=Path.GetExtension(path);
            int part;
            return ext.Length>=4 && int.TryParse(ext.Substring(1),out part) &&
                path.EndsWith(".7z"+ext,StringComparison.OrdinalIgnoreCase) && Inputs.Contains(Path.ChangeExtension(path,"001"));
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool MoveFileEx(string source,string target,uint flags);

        // The staged file already carries the incoming archive's download zone.
        // Move it on the same volume without deleting the destination first.
        void Replace(string item,string target) {
            Archive.CheckParents(Path.GetDirectoryName(target));
            Archive.NoLink(target);
            if((File.GetAttributes(target)&(FileAttributes.ReadOnly|FileAttributes.System|FileAttributes.Hidden))!=0)
                throw new IOException("보호된 파일을 덮어쓸 수 없습니다.\n"+target);
            if(!MoveFileEx(item,target,1))throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message+"\n"+target);
            Replaced++;moved++;
        }
        string Place(string item,string target,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            Archive.NoLink(item);
            bool dir=Directory.Exists(item);
            bool existingDir=Directory.Exists(target);
            if(existingDir || File.Exists(target)) {
                if(dir && existingDir && Action!=DuplicateAction.Rename) {
                    Archive.CheckParents(target);
                    foreach(string child in Directory.GetFileSystemEntries(item))
                        Place(child,Archive.SafePath(target,Path.GetFileName(child)),token);
                    return target;
                }
                DuplicateAction decision=Action;
                if(dir || existingDir || Protected(target)) {
                    if(decision!=DuplicateAction.Skip)decision=DuplicateAction.Rename;
                } else if(decision==DuplicateAction.Ask) {
                    Archive.NoLink(target);
                    if(Choose==null)throw new OperationCanceledException();
                    decision=Choose(item,target);
                    token.ThrowIfCancellationRequested();
                }
                if(decision==DuplicateAction.Skip){Skipped++;return target;}
                if(decision==DuplicateAction.Replace){Replace(item,target);return target;}
                if(decision!=DuplicateAction.Rename)throw new OperationCanceledException();
                target=Archive.Unique(target,dir);
                Renamed++;
            }
            Archive.CheckParents(Path.GetDirectoryName(target));
            if(dir)Directory.Move(item,target);
            else File.Move(item,target);
            moved++;
            return target;
        }
        internal string Publish(ref string stage,string target,string input,ExtractMode mode,CancellationToken token,string[] dragRoots=null) {
            if(Inputs==null)Inputs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Inputs.Add(input);
            string parent=dragRoots==null?Path.GetDirectoryName(target):target;
            Archive.CheckParents(parent);
            string[] roots=null;
            if(mode!=ExtractMode.Folder) {
                if(dragRoots==null)roots=Directory.GetFileSystemEntries(stage);
                else {
                    roots=new string[dragRoots.Length];
                    for(int i=0;i<roots.Length;i++) {
                        token.ThrowIfCancellationRequested();
                        roots[i]=Archive.SafePath(stage,dragRoots[i]);
                        Archive.CheckParents(Path.GetDirectoryName(roots[i]));
                        Archive.NoLink(roots[i]);
                    }
                }
            }
            try {
                if(mode==ExtractMode.Folder || (mode==ExtractMode.Smart && roots.Length!=1)) {
                    string actual=Place(stage,target,token);
                    if(!Directory.Exists(stage))stage=null;
                    return actual;
                }
                string result=parent;
                foreach(string item in roots) {
                    string path=Place(item,Archive.SafePath(parent,Path.GetFileName(item)),token);
                    if(roots.Length==1)result=path;
                }
                return result;
            } catch(OperationCanceledException){throw;}
            catch(Exception ex) {
                if(moved==0)throw;
                throw new IOException("이미 저장한 항목은 그대로 두었습니다.\n"+parent+"\n"+ex.Message,ex);
            }
        }
    }
}
