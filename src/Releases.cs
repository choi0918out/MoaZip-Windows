using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Moa {
    internal sealed class Release {
        const string Repository="choi0918out/MoaZip-Windows";
        internal const string Page="https://github.com/"+Repository+"/releases/latest";
        internal const string Api="https://api.github.com/repos/"+Repository+"/releases/latest";
        internal const int ZipLimit=64*1024*1024;
        internal static readonly Version Current=typeof(Release).Assembly.GetName().Version;
        internal string Label,Digest;
        internal Version Number;
        internal int Size;
        internal string Url {get{return "https://github.com/"+Repository+"/releases/download/v"+Label+"/MoaZip-"+Label+"-win-x64.zip";}}
        internal bool Newer {get{return Number>Current;}}

        [DataContract] sealed class Metadata {
            [DataMember(IsRequired=true)] internal string tag_name {get;set;}
            [DataMember(IsRequired=true)] internal bool prerelease {get;set;}
            [DataMember(IsRequired=true)] internal bool draft {get;set;}
            [DataMember(IsRequired=true)] internal Asset[] assets {get;set;}
        }
        [DataContract] sealed class Asset {
            [DataMember] internal string name {get;set;}
            [DataMember] internal string digest {get;set;}
            [DataMember] internal string browser_download_url {get;set;}
            [DataMember] internal long size {get;set;}
        }
        internal static Version ParseTag(string tag) {
            Version number;
            if(!Regex.IsMatch(tag??"",@"\Av[0-9]{1,5}\.[0-9]{1,5}(\.[0-9]{1,5})?\z") ||
                !Version.TryParse(tag.Substring(1),out number) || number.ToString()!=tag.Substring(1) ||
                Math.Max(number.Major,Math.Max(number.Minor,number.Build))>65534)
                throw new InvalidDataException("정식 버전 번호를 확인할 수 없습니다.");
            return new Version(number.Major,number.Minor,Math.Max(0,number.Build),0);
        }
        internal static Release Parse(byte[] json) {
            var serializer=new DataContractJsonSerializer(typeof(Metadata));
            Metadata data;
            using(var stream=new MemoryStream(json))data=(Metadata)serializer.ReadObject(stream);
            if(data==null || data.prerelease || data.draft || data.assets==null)
                throw new InvalidDataException("정식 릴리스가 아닙니다.");
            var result=new Release{Number=ParseTag(data.tag_name),Label=data.tag_name.Substring(1)};
            var matches=data.assets.Where(a=>a!=null && a.name=="MoaZip-"+result.Label+"-win-x64.zip").ToArray();
            if(matches.Length==1 && matches[0].browser_download_url==result.Url &&
                matches[0].size>0 && matches[0].size<=ZipLimit && Regex.IsMatch(matches[0].digest??"",@"\Asha256:[0-9a-fA-F]{64}\z")) {
                result.Digest=matches[0].digest.Substring(7).ToUpperInvariant();
                result.Size=(int)matches[0].size;
            }
            return result;
        }
        internal static bool AssetRedirect(Uri next) {
            return next.IsAbsoluteUri && next.Scheme==Uri.UriSchemeHttps && next.IsDefaultPort &&
                next.UserInfo=="" && next.Fragment=="" && next.Host=="release-assets.githubusercontent.com";
        }
#if UPDATE_HTTP_TEST
        internal static Func<HttpMessageHandler> TestTransport {get;set;}
#endif
        static HttpMessageHandler Transport() {
#if UPDATE_HTTP_TEST
            if(TestTransport!=null)return TestTransport();
#endif
            return new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
        }
        static async Task<byte[]> Fetch(string url,int limit,bool asset,CancellationToken stop) {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop))
            using(var client=new HttpClient(Transport())) {
                timeout.CancelAfter(TimeSpan.FromSeconds(asset?120:15));
                client.Timeout=Timeout.InfiniteTimeSpan;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("MoaZip/"+Current.ToString(3));
                if(!asset)client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                var uri=new Uri(url);
                for(int hop=0;hop<=3;hop++) {
                    using(var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false)) {
                        int status=(int)response.StatusCode;
                        if(asset && (status==301 || status==302 || status==303 || status==307 || status==308)) {
                            var next=response.Headers.Location;
                            if(next==null || !AssetRedirect(next))throw new InvalidDataException("허용되지 않은 다운로드 주소입니다.");
                            uri=next;continue;
                        }
                        if(response.StatusCode!=HttpStatusCode.OK)throw new IOException("GitHub 응답 오류 (HTTP "+status+")");
                        if(response.Content.Headers.ContentLength>limit)throw new InvalidDataException("다운로드 크기가 제한을 초과했습니다.");
                        using(timeout.Token.Register(response.Dispose))
                        using(var source=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using(var output=new MemoryStream()) {
                            var buffer=new byte[65536];
                            int count;
                            while((count=await source.ReadAsync(buffer,0,buffer.Length,timeout.Token).ConfigureAwait(false))>0) {
                                if(output.Length+count>limit)throw new InvalidDataException("다운로드 크기가 제한을 초과했습니다.");
                                output.Write(buffer,0,count);
                            }
                            return output.ToArray();
                        }
                    }
                }
                throw new InvalidDataException("다운로드 주소 변경이 너무 많습니다.");
            }
        }
        internal static async Task<Release> Check(CancellationToken stop) {
            return Parse(await Fetch(Api,1024*1024,false,stop).ConfigureAwait(false));
        }
        internal async Task<byte[]> Download(CancellationToken stop) {
            if(Digest==null)throw new InvalidDataException("설치 파일의 SHA-256 정보가 없습니다.");
            var bytes=await Fetch(Url,Size,true,stop).ConfigureAwait(false);
            Verify(bytes);
            return bytes;
        }
        internal void Verify(byte[] bytes) {
            if(bytes.Length!=Size || bytes.Length==0 || bytes.Length>ZipLimit || Hash(new MemoryStream(bytes))!=Digest)
                throw new InvalidDataException("설치 파일 크기 또는 SHA-256이 일치하지 않습니다.");
        }
        internal static string Hash(Stream stream) {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
    }
}
