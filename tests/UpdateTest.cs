using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Text;
using System.Threading;
using Moa;

class UpdateTest {
    static void Assert(bool valid){if(!valid)throw new Exception("조건 불일치");}
    static void Reject(Action action) {
        try {action();}catch(InvalidDataException){return;}catch(IOException){return;}
        throw new Exception("거부하지 않음");
    }
    static Release Meta(string json){return Release.Parse(Encoding.UTF8.GetBytes(json));}
    sealed class Stub : HttpMessageHandler {
        internal Func<Uri,HttpResponseMessage> Reply {get;set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            return Task.FromResult(Reply(request.RequestUri));
        }
    }
    static HttpResponseMessage Redirect(string url) {
        var response=new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location=new Uri(url);return response;
    }
    static HttpResponseMessage Body(byte[] data) {
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)};
    }
    static void TestFetch(string json) {
        var data=new byte[]{1,2,3};
        json=json.Replace(new string('a',64),Release.Hash(new MemoryStream(data)));
        const string storage="https://release-assets.githubusercontent.com/file";
        var cancel=CancellationToken.None;
        Release.TestTransport=()=>new Stub{Reply=uri=>{
            if(uri.AbsoluteUri==Release.Api)return Body(Encoding.UTF8.GetBytes(json));
            if(uri.AbsoluteUri==storage)return Body(data);
            Assert(uri.AbsoluteUri==Meta(json).Url);
            return Redirect(storage);
        }};
        var release=Release.Check(cancel).GetAwaiter().GetResult();
        Assert(release.Download(cancel).GetAwaiter().GetResult().SequenceEqual(data));
        Action fetch=()=>release.Download(cancel).GetAwaiter().GetResult();
        Release.TestTransport=()=>new Stub{Reply=uri=>Redirect("https://example.org")};Reject(fetch);
        Release.TestTransport=()=>new Stub{Reply=uri=>Redirect(storage)};Reject(fetch);
        Reject(()=>Release.Check(cancel).GetAwaiter().GetResult());
        Release.TestTransport=()=>new Stub{Reply=uri=>Body(new byte[4])};Reject(fetch);
        Release.TestTransport=()=>new Stub{Reply=uri=>Body(new byte[3])};Reject(fetch);
        Release.TestTransport=()=>new Stub{Reply=uri=>new HttpResponseMessage(HttpStatusCode.Forbidden)};Reject(fetch);
        Release.TestTransport=null;
        Console.WriteLine("HTTP 요청·리디렉션·크기 제한·본문 검증·오류 통과");
    }
    static void TestMetadata(string temp) {
        Assert(Release.ParseTag("v2.11")==Release.ParseTag("v2.11.0"));
        Assert(Release.ParseTag("v2.12")>Release.ParseTag("v2.9.99"));
        foreach(var tag in new[]{"2.12","v2.12.0.1","v2.12.0-beta","v2.12\n","v2.012","v2.65535","v2/evil"})
            Reject(()=>Release.ParseTag(tag));
        string url=new Release{Label="3.0"}.Url;
        string json="{\"tag_name\":\"v3.0\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"MoaZip-3.0-win-x64.zip\",\"size\":3,\"browser_download_url\":\""+
            url+"\",\"digest\":\"sha256:"+new string('a',64)+"\"}]}";
        Assert(Meta(json).Digest!=null);
        TestFetch(json);
        Reject(()=>Meta(json.Replace("false","true")));
        foreach(string bad in new[]{json.Replace("sha256:",""),json.Replace("x64","arm64"),json.Replace("https:","http:"),json.Replace(":3,",":999999999,")})
            Assert(Meta(bad).Digest==null);
        Assert(Release.AssetRedirect(new Uri("https://release-assets.githubusercontent.com/a")));
        foreach(var bad in new[]{"http://release-assets.githubusercontent.com/a","https://release-assets.githubusercontent.com.evil.org","https://example.org@release-assets.githubusercontent.com","https://release-assets.githubusercontent.com:8443/"})
            Assert(!Release.AssetRedirect(new Uri(bad)));
        var options=Path.Combine(temp,"operations.txt");
        var now=DateTime.UtcNow;
        string file=UpdateOptions.FileName(options);
        Assert(!UpdateOptions.Enabled(options) && !UpdateOptions.Due(options,now));
        foreach(string bad in new[]{"","0","on","11","1 ","1\n","1234567890123"}) {
            File.WriteAllText(file,bad);
            Assert(!UpdateOptions.Enabled(options) && !UpdateOptions.Due(options,now));
        }
        Assert(!File.Exists(Path.ChangeExtension(file,"last")));
        Performance.WriteSetting(file,"1");
        Assert(UpdateOptions.Enabled(options) && UpdateOptions.Due(options,now) && !UpdateOptions.Due(options,now.AddHours(23)));
        Assert(UpdateOptions.Due(options,now.AddDays(1)));
        File.WriteAllText(UpdateOptions.FileName(options),"0");
        Assert(!UpdateOptions.Due(options,now.AddDays(5)));
        Console.WriteLine("버전·메타데이터·주소·확인 간격 통과");
    }
    static byte[] Poison(byte[] bytes,string name) {
        using(var stream=new MemoryStream()) {
            stream.Write(bytes,0,bytes.Length);stream.Position=0;
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Update)) {
                var entry=zip.GetEntry("MoaZip/README.md");
                if(name=="link")entry.ExternalAttributes=(int)FileAttributes.ReparsePoint;
                else {
                    entry.Delete();
                    using(var f=zip.CreateEntry(name).Open())f.WriteByte(1);
                }
            }
            return stream.ToArray();
        }
    }
    static Release Describe(byte[] bytes,Version version) {
        return new Release{Size=bytes.Length,Digest=Release.Hash(new MemoryStream(bytes)),Number=version};
    }
    static int Main(string[] args) {
        string temp=UpdateFiles.Fresh(Path.GetFullPath("build"),"test");
        try {
            if(args[0]=="--local") {
                var latest=Release.Parse(File.ReadAllBytes(args[1]));
                UpdateFiles.Unpack(File.ReadAllBytes(args[2]),UpdateFiles.Fresh(temp,"live"),latest);
                Console.WriteLine("GitHub v"+latest.Label+" "+latest.Size+" "+latest.Digest+" 공식 ZIP 검증 통과");
                return 0;
            }
            if(args[0]=="--online") {
                var latest=Release.Check(CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("GitHub v"+latest.Label+" "+latest.Size+" "+latest.Digest);
                var download=latest.Download(CancellationToken.None).GetAwaiter().GetResult();
                UpdateFiles.Unpack(download,UpdateFiles.Fresh(temp,"live"),latest);
                Console.WriteLine("공식 ZIP 검증 통과");return 0;
            }
            TestMetadata(temp);
            byte[] bytes=File.ReadAllBytes(args[0]);
            Version version=Release.Current;
            var release=Describe(bytes,version);
            string stage=UpdateFiles.Fresh(temp,"stage");
            Reject(()=>release.Verify(new byte[bytes.Length]));
            foreach(var name in new[]{"MoaZip/../out","MoaZip/7z.dll","MoaZip/README.md:bad","MoaZip\\README.md","link","MoaZip/readme.md","/README.md"}) {
                byte[] bad=Poison(bytes,name);
                Reject(()=>UpdateFiles.Unpack(bad,UpdateFiles.Fresh(temp,"reject"),Describe(bad,version)));
            }
            Reject(()=>UpdateFiles.Unpack(bytes,UpdateFiles.Fresh(temp,"reject"),Describe(bytes,new Version(9,9,9,0))));
            Reject(()=>UpdateFiles.Location(Path.Combine(temp,@"dist\2.12.0\MoaZip")));
            var hashes=UpdateFiles.Unpack(bytes,stage,release);
            Console.WriteLine("ZIP 경로·중복·구성·해시·버전 검증 통과");
            if(args.Length==1)return 0;
            byte[] oldBytes=File.ReadAllBytes(args[1]);
            Version old=Release.ParseTag("v2.11.1");
            string root=UpdateFiles.Fresh(temp,"current");
            var previous=UpdateFiles.Unpack(oldBytes,root,Describe(oldBytes,old));
            Action apply=()=>UpdateFiles.Apply(root,stage,old,version,hashes,()=>true);
            string keep=Path.Combine(root,"keep.txt");
            File.WriteAllText(keep,"keep");
            Reject(apply);Assert(File.ReadAllText(keep)=="keep");File.Delete(keep);
            using(var locked=File.OpenRead(Path.Combine(root,"MoaZipMenu.dll")))Reject(apply);
            UpdateFiles.Check(root,old,false,previous);
            Reject(()=>UpdateFiles.Apply(root,stage,old,version,hashes,()=>{throw new IOException("재시작 실패");}));
            UpdateFiles.Check(root,old,false,previous);
            apply();
            UpdateFiles.Check(root,version,false,hashes);
            Console.WriteLine("기존 배포본·사용자 파일·잠금·교체·복원 통과");
            return 0;
        } catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally {Directory.Delete(temp,true);}
    }
}
