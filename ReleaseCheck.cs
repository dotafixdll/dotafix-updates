using System;
using System.IO;
using System.Text;
namespace DotaFix {
static class ReleaseCheck {
    sealed class LocalTransport : ITransport {
        readonly string release; public int Downloads;
        public LocalTransport(string folder) {release=folder;}
        public void Download(string url,string target,long limit,Action<long,long> progress) {
            string name=Path.GetFileName(new Uri(url).AbsolutePath);if(!url.StartsWith(Engine.Repo+"/"))throw new Exception("Unexpected URL");
            string from=Path.Combine(release,name);if(new FileInfo(from).Length>limit)throw new Exception("Download bound");File.Copy(from,target);Downloads++;
        }
    }
    static int Main(string[] args) {
        string root=Path.Combine(Path.GetTempPath(),"DotaFixReleaseCheck-"+Guid.NewGuid().ToString("N"));
        try {
            string release=Path.GetFullPath(args[0]),key=File.ReadAllText(args[1]);Directory.CreateDirectory(root);
            string melonity=Path.Combine(root,"Melonity"),dll=Path.Combine(root,"Downloads","melonityfix.dll"),data=Path.Combine(root,"data");
            string config=Path.Combine(melonity,"configs","personal.json");Directory.CreateDirectory(Path.GetDirectoryName(config));File.WriteAllText(config,"personal-config-preserved");
            var transport=new LocalTransport(release);var e=new Engine(transport,key,melonity,dll,data,()=>false,null);
            var first=e.Run();if(first.Changed<1500)throw new Exception("Incomplete payload");
            var second=e.Run();if(second.Changed!=0)throw new Exception("Unexpected repeat changes");
            var api=Path.Combine(melonity,"native","scripts","api.jsc");File.WriteAllText(api,"damaged");
            var third=e.Run();if(third.Changed!=1)throw new Exception("Repair failed");
            if(File.ReadAllText(config)!="personal-config-preserved")throw new Exception("Personal config changed");
            Console.WriteLine("Production release verified: "+first.Changed+" files; fresh install, no-op update, single-file repair, config preservation.");
            Console.WriteLine("Local fixtures only; current Melonity and DLL were not modified.");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
        finally {
            string full=Path.GetFullPath(root);
            if(full.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(full).StartsWith("DotaFixReleaseCheck-")&&Directory.Exists(full))Directory.Delete(full,true);
        }
    }
}
}
