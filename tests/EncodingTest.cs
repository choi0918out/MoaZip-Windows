using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Moa;

class EncodingTest {
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static void Make(string file,int page,string name) {
        using(var zip=new ZipArchive(File.Create(file),ZipArchiveMode.Create,false,Encoding.GetEncoding(page))) {
            using(var writer=new StreamWriter(zip.CreateEntry(name).Open()))writer.Write("검증 123");
            using(var writer=new StreamWriter(zip.CreateEntry("readme.txt").Open()))writer.Write("readme");
        }
    }
    static void Verify(string root,int cp,string name) {
        string file=Path.Combine(root,cp+".zip");
        Make(file,cp,name);
        byte[] original=File.ReadAllBytes(file);
        var job=new Job();
        var detected=Archive.Open(file,job);
        Console.WriteLine("expected {0}, detected {1}, unmarked names {2}",cp,detected.Names.Detected,detected.Names.Samples.Count>0);
        Check(detected.Names.Detected==cp,"detection "+cp);
        Check(detected.Items[0].Relative==name.Replace('/','\\'),"listing "+cp);
        string output=detected.Extract(Path.Combine(root,"auto"),null,job);
        Check(File.ReadAllText(Path.Combine(output,name))=="검증 123","auto extract "+cp);
        var manual=Archive.Open(file,job,cp);
        string selected=manual.Extract(Path.Combine(root,"manual"),new uint[]{0},job);
        Check(File.ReadAllText(Path.Combine(selected,name))=="검증 123" && !File.Exists(Path.Combine(selected,"readme.txt")),"select "+cp);
        if(cp==65001) {
            var explicitUtf8=Archive.Open(file,job,932);
            Check(explicitUtf8.Items[0].Relative==detected.Items[0].Relative,"flagged UTF-8");
        } else if(cp!=1252) {
            var alternate=Archive.Open(file,job,1252);
            Check(alternate.Items[0].Relative!=detected.Items[0].Relative,"switch "+cp);
            var altDir=alternate.Extract(Path.Combine(root,"western"),null,job);
            Check(File.Exists(Path.Combine(altDir,alternate.Items[0].Relative)),"listing mismatch "+cp);
        }
        Check(original.SequenceEqual(File.ReadAllBytes(file)),"original changed");
    }
    // Build an AES fixture by replacing the same-length ASCII name in both headers.
    static void LegacyAes(string root) {
        const string name="日本語の説明書.txt";
        byte[] raw=Encoding.GetEncoding(932).GetBytes(name);
        string plain=Path.Combine(root,new string('x',raw.Length-4)+".txt");
        File.WriteAllText(plain,"test data");
        string zip=Path.Combine(root,"legacy-aes.zip");
        var job=new Job{Secret="Test1234!"};
        Archive.Create(new[]{plain},zip,5,job);
        var content=File.ReadAllBytes(zip);
        var marker=Encoding.ASCII.GetBytes(Path.GetFileName(plain));
        int count=0;
        for(int i=0;i<=content.Length-marker.Length;i++){
            if(content[i]!='x'|| !marker.SequenceEqual(content.Skip(i).Take(marker.Length)))continue;
            Array.Copy(raw,0,content,i,raw.Length);
            count++;
        }
        Check(count==2,"AES fixture");
        File.WriteAllBytes(zip,content);
        var auto=Archive.Open(zip,job);
        Check(!auto.UsesRust && auto.Names.Detected==932 && auto.Items[0].Name==name,"AES detection");
        var other=Archive.Open(zip,job,1252);
        Check(other.Items[0].Name!=name,"AES alternate");
        var chosen=Archive.Open(zip,job,932);
        var target=chosen.Extract(Path.Combine(root,"secure"),null,job);
        Check(File.ReadAllText(Path.Combine(target,name))=="test data","AES extraction");
        Console.WriteLine("AES + Shift-JIS PASS");
    }
    static int Main(){
        var root=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,"build","names-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            Verify(root,949,"가족사진/한국어 파일 이름과 설명서.txt");
            Verify(root,932,"日本語のファイル/取り扱い説明書と写真.txt");
            Verify(root,936,"压缩文件/简体中文使用说明书和图片.txt");
            Verify(root,950,"壓縮檔案/繁體中文使用說明書與圖片.txt");
            Verify(root,1251,"Документы/Описание программы.txt");
            Verify(root,1252,"Français/résumé de Noël et fête.txt");
            Verify(root,874,"รูปภาพ/เอกสารภาษาไทย.txt");
            Verify(root,65001,"한글과 日本語/사진.jpg");
            LegacyAes(root);
            string f=Path.Combine(root,"ambiguous.zip");
            Make(f,932,"猫.txt");
            var manual=Archive.Open(f,new Job(),932);
            Check(manual.Items[0].Name=="猫.txt","manual correction");
            Make(f,932,"ソフト/ソ.txt");
            Check(Archive.Open(f,new Job(),932).Items[0].Relative=="ソフト\\ソ.txt","Shift-JIS 0x5c");
            Make(f,932,"画像/ソ");
            var last=Archive.Open(f,new Job(),932);
            var lastDir=last.Extract(Path.Combine(root,"trailing"),null,new Job());
            Check(File.ReadAllText(Path.Combine(lastDir,"画像/ソ"))=="검증 123","last byte 0x5c");
            Make(f,932,"../危険.txt");
            try { Archive.Open(f,new Job(),932);throw new Exception("unsafe name accepted"); }catch(InvalidDataException){}
            Console.WriteLine("Manual correction, DBCS separator, traversal rejection PASS");
            return 0;
        } catch(Exception e) {Console.WriteLine(e);return 1;}
        finally {Directory.Delete(root,true);}
    }
}
