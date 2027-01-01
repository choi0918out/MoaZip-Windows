using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using Moa;

[assembly: AssemblyProduct("모아집")]
#if NEXT_BUILD
[assembly: AssemblyVersion("3.0.1.0")]
#else
[assembly: AssemblyVersion("3.0.0.0")]
#endif

// This executable runs only inside an isolated copy of the package. No app settings or shell integration.
internal static class UpdateHost {
    static string Fixture(string name){return Path.Combine(Environment.GetEnvironmentVariable("MOAZIP_TEST_ROOT"),name);}
    internal static void Trace(string value){
        for(int i=0;i<10;i++) {
            try {File.AppendAllText(Fixture("trace.txt"),value+Environment.NewLine);return;}
            catch(IOException){Thread.Sleep(30);}
        }
    }
    internal static Release TestRelease() {
        byte[] bytes=File.ReadAllBytes(Fixture("next.zip"));
        return new Release{Number=new Version(3,0,1,0),Size=bytes.Length,Digest=Release.Hash(new MemoryStream(bytes))};
    }
    [STAThread] static int Main(string[] args) {
        try {
            string scenario=Environment.GetEnvironmentVariable("MOAZIP_SCENARIO");
            if(args.Length==1 && args[0]==UpdateHelper.ApplyArg){UpdateHelper.Run();return 0;}
            if(args.Length==1 && args[0]==UpdateHelper.RestartArg) {
                if(scenario=="crash" && Release.Current.Build==1)return 1;
                Trace("restart "+Release.Current);
                var app=new Application();
                var window=new Window{Width=100,Height=100,ShowInTaskbar=false,ShowActivated=false,WindowStyle=WindowStyle.None,Opacity=0,Content=new System.Windows.Controls.TextBlock{Text="모아집"}};
                var timeout=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
                timeout.Tick+=delegate{timeout.Stop();window.Close();};timeout.Start();
                window.ContentRendered+=async delegate {
                    UpdateHelper.Complete();
                    Trace("ready "+Release.Current);
                    await System.Threading.Tasks.Task.Delay(1350);
                    window.Close();
                };
                app.Run(window);
                return 0;
            }
            var helper=UpdateHelper.Prepare(File.ReadAllBytes(Fixture("next.zip")),CancellationToken.None);
            if(scenario=="cancel"){helper.Dispose();Trace("cancelled");}
            else helper.Commit();
            return 0;
        } catch(Exception ex){Trace(ex.ToString());return 1;}
    }
}
