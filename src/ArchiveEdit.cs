using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Moa {
    // The plan is a snapshot. No output exists until the user confirms it.
    internal sealed class ArchiveEdit {
        internal readonly Archive Original;
        internal readonly string Folder;
        internal readonly List<Entry> Added=new List<Entry>();
        internal readonly List<Entry> Removed=new List<Entry>();
        internal readonly List<Entry> Conflicts=new List<Entry>();
        readonly HashSet<string> paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal int Renamed,Replaced,Skipped;
        internal ArchiveEdit(Archive original,string folder) {Original=original;Folder=folder;}
        internal void Index(string name) {paths.Add(name);}
        internal List<Entry> Resolve(DuplicateAction action) {
            var excluded=new HashSet<uint>(Removed.Select(x=>x.Id));
            var incoming=new List<Entry>();
            var used=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
            var conflicts=Conflicts.ToDictionary(x=>x.Relative,StringComparer.OrdinalIgnoreCase);
            Renamed=Replaced=Skipped=0;
            foreach(var item in Added) {
                Entry old;
                if(!conflicts.TryGetValue(item.Relative,out old)){incoming.Add(item);continue;}
                if(action==DuplicateAction.Skip){Skipped++;continue;}
                if(action==DuplicateAction.Replace){excluded.Add(old.Id);Replaced++;incoming.Add(item);continue;}
                if(action!=DuplicateAction.Rename)throw new OperationCanceledException();
                string stem=Path.Combine(item.Parent,Path.GetFileNameWithoutExtension(item.Name));
                string ext=Path.GetExtension(item.Name),name;
                int i=2;
                do {name=Archive.Validate(stem+" ("+(i++)+")"+ext);}while(!used.Add(name));
                incoming.Add(new Entry{Relative=name,Source=item.Source,Size=item.Size,Modified=item.Modified});
                Renamed++;
            }
            return Original.Items.Where(x=>!excluded.Contains(x.Id)).Concat(incoming).ToList();
        }
    }
    public partial class Archive {
        bool protectedHeader;
        string editingLimit;
        internal string EditLimit {
            get {
                if(editingLimit!=null)return editingLimit;
                var ext=Path.GetExtension(FileName).ToLowerInvariant();
                if(embedded!=null)return editingLimit="내부 압축 파일은 밖으로 꺼내서 편집하세요.";
                if(ext!=".zip" && ext!=".7z")return editingLimit="일반 ZIP과 7Z 파일만 편집할 수 있습니다.";
                if(protectedHeader || Items.Any(x=>x.Encrypted))return editingLimit="암호화된 압축 파일은 읽기 전용입니다.";
                return editingLimit="";
            }
        }
        void CheckEditable() {
            if(EditLimit!="")throw new IOException(EditLimit);
            NoLink(FileName);
            var file=new FileInfo(FileName);
            if(file.IsReadOnly || (file.Attributes&FileAttributes.System)!=0)throw new IOException("읽기 전용 파일은 편집할 수 없습니다.");
            if(file.Length!=Length || file.LastWriteTimeUtc!=stamp)throw new IOException("압축 파일이 변경되었습니다. 다시 열어 주세요.");
        }
        internal ArchiveEdit PlanEdit(string folder,string[] sources,Entry[] remove,CancellationToken token) {
            CheckEditable();
            token.ThrowIfCancellationRequested();
            if((sources==null)==(remove==null))throw new ArgumentException("추가 또는 삭제할 항목을 선택하세요.");
            var plan=new ArchiveEdit(this,folder);
            var existing=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            var dirs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in Items) {
                token.ThrowIfCancellationRequested();
                if(existing.ContainsKey(item.Relative))throw new IOException("압축 파일 안에 중복 경로가 있어 편집할 수 없습니다.\n"+item.Relative);
                existing.Add(item.Relative,item);
                plan.Index(item.Relative);
                for(string d=item.Folder?item.Relative:item.Parent;!String.IsNullOrEmpty(d);d=Path.GetDirectoryName(d)) {
                    string previous;
                    if(dirs.TryGetValue(d,out previous)) {
                        if(previous!=d)throw new IOException("대소문자만 다른 폴더가 있어 편집할 수 없습니다.\n"+d);
                        break;
                    }
                    dirs.Add(d,d);plan.Index(d);
                }
            }
            if(Items.Any(x=>!x.Folder && dirs.ContainsKey(x.Relative)))throw new IOException("파일과 폴더의 경로가 겹쳐 편집할 수 없습니다.");
            if(remove!=null) {
                foreach(var item in remove) {
                    if(item.ImplicitFolder) {
                        if(!dirs.ContainsKey(item.Relative))throw new IOException("삭제할 폴더를 확인하세요.");
                    } else if(item.Id>=Items.Count || Items[(int)item.Id]!=item)throw new IOException("삭제할 항목을 확인하세요.");
                }
                foreach(uint id in Expand(remove))plan.Removed.Add(Items[(int)id]);
                if(plan.Removed.Count==0)throw new IOException("삭제할 항목이 없습니다.");
                return plan;
            }
            if(folder.Length>0 && (!dirs.ContainsKey(folder) || dirs[folder]!=folder))throw new IOException("추가할 폴더가 없습니다.");
            var input=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string source in sources) {
                token.ThrowIfCancellationRequested();
                string path=Path.GetFullPath(source).TrimEnd('\\');
                string name=Validate(Path.GetFileName(path));
                if(String.Equals(path,FileName,StringComparison.OrdinalIgnoreCase) ||
                   FileName.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("편집 중인 압축 파일이나 그 상위 폴더는 추가할 수 없습니다.");
                var batch=new List<Entry>();
                Collect(Directory.Exists(path)?(FileSystemInfo)new DirectoryInfo(path):new FileInfo(path),
                    Path.Combine(folder,name),batch,token);
                foreach(var item in batch) {
                    if(!input.Add(item.Relative))throw new IOException("추가할 항목에 같은 경로가 두 번 있습니다.\n"+item.Relative);
                    string actual;
                    if(dirs.TryGetValue(item.Relative,out actual)) {
                        if(item.Folder && item.Relative==actual)continue;
                        throw new IOException("같은 이름의 폴더가 있습니다.\n"+item.Relative);
                    }
                    Entry previous;
                    if(existing.TryGetValue(item.Relative,out previous)) {
                        if(item.Folder)throw new IOException("같은 이름의 파일이 있습니다.\n"+item.Relative);
                        plan.Conflicts.Add(previous);
                    }
                    plan.Index(item.Relative);
                    plan.Added.Add(item);
                }
            }
            if(plan.Added.Count==0)throw new IOException("새로 추가할 항목이 없습니다.");
            return plan;
        }
        void WriteEdit(string temp,List<Entry> output,int level,Job job) {
            int code=Codes(FileName)[0];
            // A Rust listing has no open native reader. Reopen the same physical file
            // and verify the index mapping before passing old item IDs to IOutArchive.
            var reader=new Archive(FileName){format=code,Length=Length,stamp=stamp,Names=Names};
            reader.WithReader(job,r=>{
                uint count;r.Count(out count);
                if(count!=Items.Count || reader.protectedHeader)throw new IOException("편집할 압축 파일을 다시 확인하세요.");
                Prop size;r.ArchiveProperty(44,out size);
                if(((long?)size.Take()??Length)!=Length)throw new IOException("추가 데이터나 분할 영역이 있는 파일은 편집할 수 없습니다.");
                for(uint i=0;i<count;i++) {
                    job.Token.ThrowIfCancellationRequested();
                    var original=Items[(int)i];
                    var entry=reader.ReadEntry(r,i);
                    if(entry.Encrypted || entry.Relative!=original.Relative || entry.Folder!=original.Folder ||
                       (!entry.Folder && (entry.Size!=original.Size || entry.Crc!=original.Crc)))
                        throw new IOException("파일명 또는 항목 정보가 달라 편집을 중단했습니다.\n"+original.Relative);
                }
                job.Route=Storage.Route(new[]{FileName},temp);
                if(job.Meter!=null)job.Meter.Describe(FormatName(FileName)+" 편집",true);
                int threads=job.Configure(code==1?Math.Min(6,Math.Max(1,output.Count(x=>x.Source!=null && !x.Folder))):2,
                    false,output.Count,"7-Zip").Threads;
                var options=new Dictionary<string,Prop>{{"x",Prop.Number(level)},{"mt",Prop.Number(threads)}};
                if(code==1)options["cu"]=Prop.Bool(true);
                ((IOptions)r).Set(options.Keys.ToArray(),options.Values.ToArray(),(uint)options.Count);
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                using(var stream=new Output(file,job.Token))
                using(var op=new Packing{Items=output,Token=job.Token,Meter=job.Meter,Report=job.Report}) {
                    int hr=((IWriter)r).Update(stream,(uint)output.Count,op);
                    op.Check(hr,"편집한 압축 파일을 저장할 수 없습니다. 여유 공간과 파일 상태를 확인하세요.");
                    file.Flush(true);
                }
            });
        }
        internal Archive CommitEdit(ArchiveEdit plan,DuplicateAction action,int level,Job job,Action verifying=null) {
            if(plan.Original!=this)throw new ArgumentException("압축 파일이 바뀌었습니다.");
            CheckEditable();
            job.Token.ThrowIfCancellationRequested();
            var entries=plan.Resolve(action);
            if(plan.Removed.Count==0 && plan.Added.Count==plan.Skipped)return this;
            string temp=Path.Combine(Path.GetDirectoryName(FileName),".moa-"+Guid.NewGuid().ToString("N")+Path.GetExtension(FileName));
            try {
                Archive verified;
                using(var guard=File.OpenRead(FileName)) {
                    CheckEditable();
                    int first=guard.ReadByte(),second=guard.ReadByte();
                    if(Names!=null?(first!=80 || second!=75):(first!=55 || second!=122))
                        throw new IOException("일반 ZIP 또는 7Z 압축 파일만 편집할 수 있습니다.");
                    WriteEdit(temp,entries,level,job);
                    job.Token.ThrowIfCancellationRequested();
                    if(verifying!=null)verifying();
                    // Writing the zone can update the modification time used by Open.
                    string zone=ReadZone(FileName);
                    if(zone!=null)Mark(temp,zone);
                    var test=new Job{Token=job.Token,Settings=job.Settings,Meter=job.Meter};
                    verified=Open(temp,test,Names==null?0:Names.Requested);
                    var expected=entries.ToDictionary(x=>x.Relative,StringComparer.Ordinal);
                    foreach(var item in verified.Items) {
                        job.Token.ThrowIfCancellationRequested();
                        Entry wanted;
                        if(!expected.TryGetValue(item.Relative,out wanted) || wanted.Folder!=item.Folder ||
                            (!item.Folder && (wanted.Size!=item.Size || (wanted.Source==null && wanted.Crc!=item.Crc))))
                            throw new InvalidDataException("편집 결과의 파일 정보가 일치하지 않습니다.\n"+item.Relative);
                        expected.Remove(item.Relative);
                    }
                    if(expected.Count!=0)throw new InvalidDataException("편집 결과에서 일부 항목이 누락되었습니다.");
                    if(verified.Items.Count!=0)verified.Extract(null,null,test);
                }
                CheckEditable();
                job.Token.ThrowIfCancellationRequested();
                File.Replace(temp,FileName,null);
                verified.FileName=FileName;
                return verified;
            } finally {if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
