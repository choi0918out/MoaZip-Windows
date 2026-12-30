using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Text;
using Moa;

class EditTest {
    static void Check(bool condition,string text){if(!condition)throw new Exception(text);}
    static void Reject(Action work) {
        try {work();} catch(IOException){return;} catch(InvalidDataException){return;} catch(OperationCanceledException){return;}
        throw new Exception("Edit should be rejected");
    }
    static ArchiveEdit Add(Archive a,string folder,params string[] files) {
        return a.PlanEdit(folder,files,null,CancellationToken.None);
    }
    static ArchiveEdit Remove(Archive a,params Entry[] files) {
        return a.PlanEdit("",null,files,CancellationToken.None);
    }
    static Archive Save(ArchiveEdit plan,DuplicateAction action=DuplicateAction.Rename,Job job=null) {
        return plan.Original.CommitEdit(plan,action,5,job??new Job());
    }
    static void Test(string root,string extension) {
        var dir=Directory.CreateDirectory(Path.Combine(root,extension)).FullName;
        string path=Path.Combine(dir,"원본."+extension);
        string file=Path.Combine(dir,"문서.txt");
        string keep=Path.Combine(dir,"보존.bin");
        var bytes=new byte[1500000];
        new Random(56).NextBytes(bytes);
        File.WriteAllBytes(keep,bytes);
        File.WriteAllText(file,"first");
        Archive.Create(new[]{keep,file},path,5,new Job());
        Archive.Mark(path,"3");
        var original=File.ReadAllBytes(path);
        var a=Archive.Open(path,new Job());
        Check(a.EditLimit=="","Editable");
        var packed=a.Items.Single(x=>x.Name=="보존.bin").Packed;
        Reject(()=>Add(a,"",path));
        Reject(()=>Add(a,"",dir));
        var folder=Directory.CreateDirectory(Path.Combine(dir,"폴더")).FullName;
        Directory.CreateDirectory(Path.Combine(folder,"빈 폴더"));
        File.WriteAllText(Path.Combine(folder,"메모.txt"),"nested");
        var plan=Add(a,"",folder);
        using(var c=new CancellationTokenSource()) {
            c.Cancel();
            Reject(()=>Save(plan,DuplicateAction.Rename,new Job{Token=c.Token}));
        }
        Check(File.ReadAllBytes(path).SequenceEqual(original),"Cancel");
        using(var c=new CancellationTokenSource()) {
            Reject(()=>a.CommitEdit(plan,DuplicateAction.Rename,5,new Job{Token=c.Token},()=>c.Cancel()));
            Check(File.ReadAllBytes(path).SequenceEqual(original) && !Directory.GetFiles(dir,".moa-*").Any(),"Cancel before verification");
        }
        Reject(()=>a.CommitEdit(plan,DuplicateAction.Rename,5,new Job(),()=>{
            var temp=Directory.GetFiles(dir,".moa-*").Single();
            using(var f=File.OpenWrite(temp)) f.SetLength(12);
        }));
        Check(File.ReadAllBytes(path).SequenceEqual(original) && !Directory.GetFiles(dir,".moa-*").Any(),"Damaged new archive");
        Console.WriteLine(extension+" adding");
        a=Save(plan);
        Check(a.Items.Count==5,"Added folder");
        Check(Archive.ReadZone(path)=="3","Zone after editing");
        if(extension=="zip") {
            Check(a.Items.Single(x=>x.Name=="보존.bin").Packed==packed,"Packed length");
            var after=File.ReadAllBytes(path);
            int data=30+BitConverter.ToUInt16(original,26)+BitConverter.ToUInt16(original,28);
            int at=30+BitConverter.ToUInt16(after,26)+BitConverter.ToUInt16(after,28);
            Check(original.Skip(data).Take((int)packed).SequenceEqual(after.Skip(at).Take((int)packed)),"Raw compressed payload");
        }
        File.WriteAllText(file,"second");
        a=Save(Add(a,"폴더",file));
        Check(a.Items.Any(x=>x.Relative==@"폴더\문서.txt"),"Current folder");
        var before=File.ReadAllBytes(path);
        a=Save(Add(a,"",file),DuplicateAction.Skip);
        Check(before.SequenceEqual(File.ReadAllBytes(path)),"Skipped conflict");
        a=Save(Add(a,"",file));
        Check(a.Items.Any(x=>x.Relative=="문서 (2).txt"),"Rename");
        a=Save(Add(a,"",file),DuplicateAction.Replace);
        string dest=a.Extract(Path.Combine(dir,"result"),null,new Job());
        Check(File.ReadAllText(Path.Combine(dest,"문서.txt"))=="second" && File.ReadAllBytes(Path.Combine(dest,"보존.bin")).SequenceEqual(bytes),"Contents");
        var child=a.Items.Single(x=>x.Relative=="폴더");
        a=Save(Remove(a,child,a.Items.Single(x=>x.Name=="메모.txt")));
        Check(a.Items.Count==3 && a.Items.All(x=>x.Parent==""),"Recursive delete");
        a=Save(Remove(a,a.Items.ToArray()));
        Check(a.Items.Count==0 && Archive.Open(path,new Job()).Items.Count==0,"Empty archive");
        a=Save(Add(a,"",file));
        Check(a.Items.Count==1,"Reopen empty");
        var failed=Add(a,"",keep);
        var snapshot=File.ReadAllBytes(path);
        File.SetLastWriteTimeUtc(keep,DateTime.UtcNow.AddMinutes(-5));
        Reject(()=>Save(failed));
        Check(snapshot.SequenceEqual(File.ReadAllBytes(path)),"Source changed during prompt");
        File.Delete(keep);
        Reject(()=>Save(failed));
        Check(snapshot.SequenceEqual(File.ReadAllBytes(path)) && !Directory.GetFiles(dir,".moa-*").Any(),"Missing source cleanup");
        var stale=Remove(a,a.Items[0]);
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddMinutes(-3));
        Reject(()=>Save(stale));
        Check(snapshot.SequenceEqual(File.ReadAllBytes(path)),"Changed original");
        string locked=Path.Combine(dir,"locked."+extension);
        Archive.Create(new[]{file},locked,5,new Job{Secret="test"});
        var encrypted=Archive.Open(locked,new Job{Secret="test"});
        Check(encrypted.EditLimit!="","Encrypted edit guard");
        Reject(()=>Add(encrypted,"",file));
        Console.WriteLine(extension+" folder, raw reuse, conflicts, delete, empty, stale, password, cleanup PASS");
    }
    static int Main(){
        var root=Directory.CreateDirectory(Path.GetFullPath("build/edit-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Test(root,"zip");Test(root,"7z");
            string zip=Path.Combine(root,"한글.zip");
            using(var z=new ZipArchive(File.Create(zip),ZipArchiveMode.Create,false,Encoding.GetEncoding(949))) {
                using(var s=z.CreateEntry("자료/메모.txt").Open())s.WriteByte(1);
                using(var s=z.CreateEntry("keep.txt").Open())s.WriteByte(2);
            }
            var src=Archive.Open(zip,new Job(),949);
            var remove=new Entry{Relative="자료",Folder=true,ImplicitFolder=true,Id=src.Items.Single(x=>x.Name=="메모.txt").Id};
            src=Save(Remove(src,remove));
            Check(src.Items.Count==1 && src.Items[0].Name=="keep.txt","Implicit delete");
            Console.WriteLine("CP949 and implicit folder PASS");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally {Directory.Delete(root,true);}
    }
}
