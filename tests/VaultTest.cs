using System;
using System.IO;
using System.Linq;
using System.Text;
using Moa;
class VaultTest {
    static void Check(bool value,string msg){if(!value)throw new Exception(msg);}
    static void Reject<T>(Action run) where T:Exception {
        try {run();}catch(T){return;}
        throw new Exception("Expected "+typeof(T).Name);
    }
    static int Main(string[] args){
        if(args.Length==1) {
            using(var store=new Vault(args[0])) {
                var item=store.Read().Match(VaultData.Identity(Path.Combine(args[0],"테스트.7z")));
                return item!=null && item.Label=="저장 예제" && item.Secret.Length>30 ? 0 : 2;
            }
        }
        var root=Path.GetFullPath(Path.Combine("build","vault-"+Guid.NewGuid().ToString("N")));
        try{
            Directory.CreateDirectory(root);
            var file=Path.Combine(root,"테스트.7z");
            File.WriteAllText(file,"1");
            var id=VaultData.Identity(file);
            string value="예제! "+Guid.NewGuid().ToString();
            var path=Path.Combine(root,"vault.dat");
            var option=new PasswordChoice{Identity=id,Value=value,Label="저장 예제",Link=true};
            using(var v=new Vault(root)) {
                option.Commit(v,file);
                Check(!File.Exists(path),"unexpected persistence");
                option.Remember=true;option.Commit(v,file);
            }
            var psi=new System.Diagnostics.ProcessStartInfo{
                FileName=System.Reflection.Assembly.GetExecutingAssembly().Location,
                Arguments="\""+root+"\"",UseShellExecute=false,CreateNoWindow=true};
            using(var check=System.Diagnostics.Process.Start(psi)) {
                check.WaitForExit();Check(check.ExitCode==0,"new process load");
            }
            Console.WriteLine("Separate process loaded saved test credential");
            var bytes=File.ReadAllBytes(path);
            Check(!Encoding.UTF8.GetString(bytes).Contains(value) && !Encoding.UTF8.GetString(bytes).Contains("저장 예제"),"plaintext");
            var master=Guid.NewGuid().ToString();
            using(var v=new Vault(root)) {
                var d=v.Read();
                Check(d.Match(id).Secret==value && d.Match("other")==null,"file binding");
                var stale=v.Read();
                var item=d.Items.Single();
                d.Automatic=false;v.Save(d);
                Check(v.Read().Match(id)==null,"disabled");
                Reject<IOException>(()=>v.Save(stale));
                d.Automatic=true;d.DefaultId=item.Id;
                d.Edit(item.Id,"변경",value+"2");v.Save(d);
                Check(v.Read().Match("other").Secret==value+"2","default");
                v.ChangeMaster(d,null,master);
            }
            using(var v=new Vault(root)){
                Reject<VaultLocked>(()=>v.Read());
                Reject<IOException>(()=>v.Read("wrong"));
                var d=v.Read(master);
                Check(d.Match(id).Label=="변경","master open");
                Reject<IOException>(()=>v.ChangeMaster(d,"wrong",""));
                v.ChangeMaster(d,master,master+"new");
                v.Dispose();
                Reject<IOException>(()=>v.Read(master));
                d=v.Read(master+"new");
                v.ChangeMaster(d,master+"new","");
                d.Remove(d.Items.Single().Id);v.Save(d);
                Check(v.Read().Items.Count==0 && d.Links.Count==0 && d.DefaultId==Guid.Empty,"delete");
                File.WriteAllBytes(path,new byte[]{1,2,3,4});
                Reject<InvalidDataException>(()=>v.Read());
                Check(File.ReadAllBytes(path).Length==4,"corrupt store overwritten");
            }
            Console.WriteLine("Vault persistence, opt-in, file links, default, edit, concurrent writes, master lock, deletion and corruption PASS");
            return 0;
        } catch(Exception e){Console.WriteLine(e);return 1;}
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
