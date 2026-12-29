using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Moa {
    internal sealed class VaultItem {
        internal Guid Id=Guid.NewGuid();
        internal string Label,Secret;
        public override string ToString(){return Label;}
    }

    internal sealed class VaultData {
        internal Guid Revision;
        internal bool Automatic=true;
        internal Guid DefaultId;
        internal readonly List<VaultItem> Items=new List<VaultItem>();
        internal readonly Dictionary<string,Guid> Links=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);

        internal VaultItem Edit(Guid id,string label,string value) {
            label=label.Trim();
            if(label.Length<1 || label.Length>100 || label.Any(Char.IsControl))
                throw new ArgumentException("이름을 1~100자로 입력해 주세요.");
            if(String.IsNullOrEmpty(value) || value.Contains('\0')) throw new ArgumentException("비밀번호를 입력해 주세요.");
            if(Items.Any(e=>e.Id!=id && String.Equals(e.Label,label,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("이미 사용 중인 이름입니다. 다른 이름을 지정해 주세요.");
            var item=Items.FirstOrDefault(e=>e.Id==id);
            if(item==null) {
                if(id!=Guid.Empty) throw new IOException("목록이 바뀌었습니다. 다시 열어 주세요.");
                item=new VaultItem();Items.Add(item);
            }
            item.Label=label;item.Secret=value;
            return item;
        }
        internal void Unlink(Guid id) {
            foreach(string key in Links.Where(x=>x.Value==id).Select(x=>x.Key).ToArray()) Links.Remove(key);
        }
        internal void Remove(Guid id) {
            Unlink(id);
            if(DefaultId==id)DefaultId=Guid.Empty;
            Items.RemoveAll(x=>x.Id==id);
        }
        internal VaultItem Match(string identity) {
            if(!Automatic)return null;
            Guid id;
            if(!Links.TryGetValue(identity,out id))id=DefaultId;
            return Items.FirstOrDefault(x=>x.Id==id);
        }
        internal static string Identity(string path) {
            var f=new FileInfo(path);
            return f.FullName+"\0"+f.Length+"\0"+f.LastWriteTimeUtc.Ticks;
        }
        internal byte[] Encode() {
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream,Encoding.UTF8,true)) {
                try {
                    w.Write(Automatic);w.Write(DefaultId.ToByteArray());w.Write(Items.Count);
                    foreach(var e in Items){w.Write(e.Id.ToByteArray());w.Write(e.Label);w.Write(e.Secret);}
                    w.Write(Links.Count);
                    foreach(var link in Links){w.Write(link.Key);w.Write(link.Value.ToByteArray());}
                    w.Flush();return stream.ToArray();
                } finally {Array.Clear(stream.GetBuffer(),0,(int)stream.Length);}
            }
        }
        internal static VaultData Decode(byte[] body) {
            using(var r=new BinaryReader(new MemoryStream(body),new UTF8Encoding(false,true))) {
                var data=new VaultData{Automatic=r.ReadBoolean(),DefaultId=new Guid(r.ReadBytes(16))};
                int n=r.ReadInt32();
                if(n<0 || n>body.Length/16)throw new InvalidDataException();
                for(int i=0;i<n;i++)data.Items.Add(new VaultItem{Id=new Guid(r.ReadBytes(16)),Label=r.ReadString(),Secret=r.ReadString()});
                n=r.ReadInt32();
                if(n<0 || n>body.Length/16)throw new InvalidDataException();
                for(int i=0;i<n;i++)data.Links.Add(r.ReadString(),new Guid(r.ReadBytes(16)));
                if(r.BaseStream.Position!=body.Length)throw new InvalidDataException();
                return data;
            }
        }
    }

    internal sealed class VaultLocked : Exception {
        internal VaultLocked():base("마스터 비밀번호로 보관함을 열어 주세요."){}
    }
    // Only encrypted snapshots are written, including labels and archive identities.
    internal sealed class Vault : IDisposable {
        const int Magic=0x31565A4D;
        const int Limit=16*1024*1024;
        readonly string file;
        byte[] key,salt;
        internal Vault(string folder=null) {
            string root=folder;
            if(root==null) {
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrWhiteSpace(local))return;
                root=Path.Combine(local,"MoaZip");
            }
            file=Path.Combine(Path.GetFullPath(root),"vault.dat");
        }
        internal bool HasMaster {get{return key!=null;}}
        static void Clear(byte[] bytes){if(bytes!=null)Array.Clear(bytes,0,bytes.Length);}
        internal Action Locked {get;set;}
        internal void Lock(){Dispose();if(Locked!=null)Locked();}
        public void Dispose(){Clear(key);key=null;salt=null;}
        [DllImport("bcrypt.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr h,string algorithm,string implementation,uint flags);
        [DllImport("bcrypt.dll")]
        static extern int BCryptDeriveKeyPBKDF2(IntPtr h,byte[] password,int length,byte[] salt,int saltLength,ulong rounds,[Out]byte[] output,int size,uint flags);
        [DllImport("bcrypt.dll")]
        static extern int BCryptCloseAlgorithmProvider(IntPtr h,uint flags);
        static byte[] Derive(string password,byte[] random) {
            IntPtr h;
            if(BCryptOpenAlgorithmProvider(out h,"SHA256",null,8)!=0)throw new CryptographicException();
            var bytes=Encoding.UTF8.GetBytes(password);
            var derived=new byte[32];
            try {
                if(BCryptDeriveKeyPBKDF2(h,bytes,bytes.Length,random,random.Length,600000,derived,derived.Length,0)!=0)
                    throw new CryptographicException();
                return derived;
            } finally {Clear(bytes);BCryptCloseAlgorithmProvider(h,0);}
        }
        void CheckLocation() {
            if(file==null)throw new IOException("Windows 로컬 앱 데이터 폴더를 찾을 수 없습니다.");
            string dir=Path.GetDirectoryName(file);
            if(dir.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(dir)).DriveType==DriveType.Network)
                throw new IOException("로컬 드라이브에서만 비밀번호를 저장할 수 있습니다.");
            for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)if(d.Exists)Archive.NoLink(d.FullName);
            if(File.Exists(file))Archive.NoLink(file);
        }
        static Guid Header(BinaryReader r,out byte[] random) {
            if(r.BaseStream.Length>Limit || r.ReadInt32()!=Magic)throw new InvalidDataException("보관함 파일 형식이 올바르지 않습니다.");
            var revision=new Guid(r.ReadBytes(16));
            int n=r.ReadByte();
            if(n!=0 && n!=16)throw new InvalidDataException();
            random=n==0?null:r.ReadBytes(n);
            return revision;
        }
        internal VaultData Read(string master=null) {
            CheckLocation();
            if(!File.Exists(file)){ Dispose();return new VaultData(); }
            using(var r=new BinaryReader(File.OpenRead(file))) {
                byte[] random;
                Guid revision=Header(r,out random);
                if(random==null || salt==null || !salt.SequenceEqual(random)) Dispose();
                if(random!=null && key==null && String.IsNullOrEmpty(master))throw new VaultLocked();
                byte[] clear=null,attempt=null;
                try {
                    if(random!=null && master!=null)attempt=Derive(master,random);
                    var body=r.ReadBytes((int)(r.BaseStream.Length-r.BaseStream.Position));
                    clear=ProtectedData.Unprotect(body,attempt??key,DataProtectionScope.CurrentUser);
                    var data=VaultData.Decode(clear);data.Revision=revision;
                    if(attempt!=null){Dispose();key=attempt;salt=random;attempt=null;}
                    return data;
                } catch(CryptographicException) {
                    throw new IOException(random==null?"이 Windows 계정에서 보관함을 열 수 없습니다. 파일 상태를 확인해 주세요.":
                        "마스터 비밀번호가 맞지 않거나 이 계정에서 보관함을 열 수 없습니다.");
                } finally {Clear(clear);Clear(attempt);}
            }
        }
        internal void Save(VaultData data){Write(data,key,salt);}
        internal void ChangeMaster(VaultData data,string current,string next) {
            if(HasMaster) {
                if(String.IsNullOrEmpty(current))throw new ArgumentException("현재 마스터 비밀번호를 입력해 주세요.");
                Read(current);
            }
            byte[] random=null,derived=null;
            try {
                if(!String.IsNullOrEmpty(next)) {
                    if(next.Length<8)throw new ArgumentException("마스터 비밀번호를 8자 이상으로 입력해 주세요.");
                    random=new byte[16];
                    using(var rng=RandomNumberGenerator.Create())rng.GetBytes(random);
                    derived=Derive(next,random);
                }
                Write(data,derived,random);Dispose();salt=random;key=derived;derived=null;
            } finally {Clear(derived);}
        }
        void Write(VaultData data,byte[] entropy,byte[] random) {
            CheckLocation();
            Directory.CreateDirectory(Path.GetDirectoryName(file));CheckLocation();
            using(var guard=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose)) {
                Guid before=Guid.Empty;
                if(File.Exists(file))using(var r=new BinaryReader(File.OpenRead(file))) {
                    byte[] old;before=Header(r,out old);
                    if(old!=null && (key==null || !old.SequenceEqual(salt)))throw new VaultLocked();
                }
                if(before!=data.Revision)throw new IOException("다른 창에서 보관함을 수정했습니다. 보관함을 다시 열어 주세요.");
                var revision=Guid.NewGuid();
                byte[] clear=data.Encode(),wrapped;
                try {wrapped=ProtectedData.Protect(clear,entropy,DataProtectionScope.CurrentUser);}
                finally {Clear(clear);}
                if(wrapped.Length>Limit-64)throw new IOException("보관함 용량을 초과했습니다.");
                string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var w=new BinaryWriter(f)) {
                        w.Write(Magic);w.Write(revision.ToByteArray());w.Write((byte)(random==null?0:random.Length));
                        if(random!=null)w.Write(random);
                        w.Write(wrapped);w.Flush();f.Flush(true);
                    }
                    if(before==Guid.Empty)File.Move(temp,file);else File.Replace(temp,file,null);
                    data.Revision=revision;
                } finally {if(File.Exists(temp))File.Delete(temp);}
            }
        }
    }

    internal sealed class PasswordChoice {
        internal string Value,Label,Identity;
        internal Guid Selected=Guid.Empty;
        internal bool Remember,Link;
        internal void Commit(Vault vault,string file) {
            if(!Remember)return;
            if(Identity!=VaultData.Identity(file))throw new IOException("파일이 변경되어 연결할 수 없습니다.");
            var data=vault.Read();
            var item=data.Items.FirstOrDefault(x=>x.Id==Selected && x.Secret==Value);
            if(Selected!=Guid.Empty && item==null)throw new IOException("저장 항목이 변경되었습니다. 다시 선택해 주세요.");
            if(item==null)item=data.Edit(Guid.Empty,Label,Value);
            if(Link) {
                string prefix=Path.GetFullPath(file)+"\0";
                foreach(string key in data.Links.Keys.Where(x=>x.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray())data.Links.Remove(key);
                data.Links[Identity]=item.Id;
            } else data.Links.Remove(Identity);
            vault.Save(data);
        }
    }
}
