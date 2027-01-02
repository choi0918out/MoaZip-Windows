using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Moa {
    internal static class InstallRecord {
        internal const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\MoaZip";
        internal const string Owner="MoaZip.Setup.1";
        internal static string Home {
            get {
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrEmpty(local))throw new IOException("사용자 폴더를 찾지 못했습니다.");
                return Path.Combine(local,@"Programs\MoaZip");
            }
        }
        internal static bool Owned(RegistryKey key,string root) {
            return key!=null && (string)key.GetValue("MoaZipOwner")==Owner &&
                String.Equals(key.GetValue("InstallLocation") as string,root,StringComparison.OrdinalIgnoreCase) &&
                String.Equals(key.GetValue("UninstallString") as string,"\""+Path.Combine(root,"Uninstall.exe")+"\"",StringComparison.OrdinalIgnoreCase);
        }
        internal static string Digest(Dictionary<string,string> hashes) {
            string list=String.Join("\n",hashes.Keys.OrderBy(k=>k,StringComparer.Ordinal).Select(k=>k+" "+hashes[k]));
            return Release.Hash(new MemoryStream(Encoding.UTF8.GetBytes(list)));
        }
        // ZIP 업데이트의 재시작이 실패하면 앱과 설치 정보가 함께 되돌아간다.
        internal static bool Restart(RegistryKey user,string root,Version version,Dictionary<string,string> hashes,Func<bool> restart) {
            using(var key=user.OpenSubKey(Key,true)) {
                if(!Owned(key,root))return restart();
                string digest=(string)key.GetValue("AppHash"),old=(string)key.GetValue("DisplayVersion");
                try {
                    key.SetValue("AppHash",Digest(hashes));
                    key.SetValue("DisplayVersion",version.ToString(3));
                    return restart();
                } catch {
                    key.SetValue("AppHash",digest);
                    key.SetValue("DisplayVersion",old);
                    throw;
                }
            }
        }
    }
}
