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
    static void Test(string root,string extension,string kind=null) {
        var dir=Directory.CreateDirectory(Path.Combine(root,extension)).FullName;
        string path=Path.Combine(dir,"원본."+extension);
        string file=Path.Combine(dir,"문서.txt");
        string keep=Path.Combine(dir,"보존.bin");
        var bytes=new byte[1500000];
        new Random(56).NextBytes(bytes);
        File.WriteAllBytes(keep,bytes);
        File.WriteAllText(file,"first");
        byte[] prefix=kind==null?new byte[0]:RepackSample.Image(kind,true);
        if(kind==null)Archive.Create(new[]{keep,file},path,5,new Job());
        else {
            string image=Path.Combine(dir,"사진."+extension.Split('.')[0]);
            File.WriteAllBytes(image,prefix);
            Check(!Archive.ImageArchive(image),"Ordinary photo");
            Archive.CreateWithImage(new[]{keep,file},path,5,new Job(),image);
            if(!path.EndsWith(".zip"))Check(Archive.ImageArchive(path),"Direct image open");
        }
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
        if(extension!="7z") {
            Check(a.Items.Single(x=>x.Name=="보존.bin").Packed==packed,"Packed length");
            var after=File.ReadAllBytes(path);
            int start=prefix.Length;
            int data=start+30+BitConverter.ToUInt16(original,start+26)+BitConverter.ToUInt16(original,start+28);
            int at=start+30+BitConverter.ToUInt16(after,start+26)+BitConverter.ToUInt16(after,start+28);
            Check(prefix.SequenceEqual(after.Take(start)) && a.FileName==path,"Image and extension after adding");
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
        Check(a.Items.Count==0 && prefix.SequenceEqual(File.ReadAllBytes(path).Take(prefix.Length)),"Empty archive");
        a=Archive.Open(path,new Job());
        Check(a.Items.Count==0 && a.EditLimit=="","Reopen empty");
        a=Save(Add(a,"",file));
        Check(a.Items.Count==1 && prefix.SequenceEqual(File.ReadAllBytes(path).Take(prefix.Length)) &&
            Archive.ReadZone(path)=="3","Re-add to empty");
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
        if(kind==null)Archive.Create(new[]{file},locked,5,new Job{Secret="test"});
        else Archive.CreateWithImage(new[]{file},locked,5,new Job{Secret="test"},Path.Combine(dir,"사진."+extension.Split('.')[0]));
        var encrypted=Archive.Open(locked,new Job{Secret="test"});
        Check(encrypted.EditLimit!="","Encrypted edit guard");
        Reject(()=>Add(encrypted,"",file));
        Console.WriteLine(extension+" folder, raw reuse, conflicts, delete, empty, stale, password, cleanup PASS");
    }
    static void Guarded(string root) {
        string file=Path.Combine(root,"제한.zip"),keep=Path.Combine(root,"기존.txt"),add=Path.Combine(root,"추가.txt");
        File.WriteAllText(keep,"first");
        File.WriteAllText(add,"extra");
        Archive.Create(new[]{keep},file,5,new Job());
        byte[] zip=File.ReadAllBytes(file),image=RepackSample.Image("PNG");
        var bad=(byte[])image.Clone();
        bad[29]^=1; // Bad IHDR CRC with intact markers and container boundaries.
        var split=(byte[])zip.Clone();
        split[split.Length-18]=1;
        var empty=new byte[22];empty[0]=80;empty[1]=75;empty[2]=5;empty[3]=6;
        foreach(var bytes in new[]{
            new byte[]{77,90,1,2}.Concat(zip),bad.Concat(zip),image.Concat(new byte[]{7}).Concat(zip),
            image.Concat(zip).Concat(new byte[]{7}),image.Concat(zip).Concat(zip),image.Concat(empty).Concat(zip),
            image.Concat(zip).Concat(empty),image.Concat(new byte[]{80,75,7,8}).Concat(zip),image.Concat(split)
        }) {
            File.WriteAllBytes(file,bytes.ToArray());
            Reject(()=>Save(Add(Archive.Open(file,new Job()),"",add)));
            Check(bytes.SequenceEqual(File.ReadAllBytes(file)),"Protected layout");
        }
        string disguised=file+".jpg";
        File.WriteAllBytes(disguised,zip);
        Check(Archive.Open(disguised,new Job()).EditLimit!="","Ordinary ZIP with image suffix");
        File.WriteAllBytes(disguised,image.Concat(zip).ToArray());
        Check(Archive.Open(disguised,new Job()).EditLimit!="","Wrong image suffix");
        var original=image.Concat(zip).ToArray();
        File.WriteAllBytes(file,original);
        var source=Archive.Open(file,new Job());
        var plan=Add(source,"",add);
        foreach(int damage in new[]{0,1,2}) {
            Reject(()=>source.CommitEdit(plan,DuplicateAction.Rename,5,new Job(),()=>{
                string temp=Directory.GetFiles(root,".moa-*").Single();
                if(damage==0) {
                    using(var f=File.OpenWrite(temp)) {f.Position=29;f.WriteByte((byte)(image[29]^1));}
                } else {
                    // A well-formed ZIP with matching names/sizes and valid CRCs but different content.
                    using(var z=new ZipArchive(File.Create(temp),ZipArchiveMode.Create,false,Encoding.UTF8)) {
                        foreach(string path in new[]{keep,add})using(var stream=z.CreateEntry(Path.GetFileName(path)).Open()) {
                            var data=File.ReadAllBytes(path);
                            if((damage==1)==(path==keep))data[0]^=1;
                            stream.Write(data,0,data.Length);
                        }
                    }
                    RepackSample.Wrap(temp,image);
                }
            }));
        }
        using(var guard=File.OpenRead(file))Reject(()=>Save(plan));
        DateTime stamp=File.GetLastWriteTimeUtc(file);
        File.Move(file,file+".old");
        File.WriteAllBytes(file,original);
        File.SetLastWriteTimeUtc(file,stamp);
        Reject(()=>Save(plan));
        Check(original.SequenceEqual(File.ReadAllBytes(file)) && !Directory.GetFiles(root,".moa-*").Any(),"Protected original and cleanup");
        Console.WriteLine("Unknown data, split/multiple ZIPs, invalid images, tampering, lock and identity guards PASS");
    }
    static int Main(){
        var root=Directory.CreateDirectory(Path.GetFullPath("build/edit-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Test(root,"zip");Test(root,"7z");
            Guarded(root);
            foreach(string extension in new[]{"jpg","jpeg","png","webp"}) {
                string kind=extension=="png"?"PNG":extension=="webp"?"WebP":"JPG";
                Test(root,extension,kind);
                Test(root,extension+".zip",kind);
            }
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
