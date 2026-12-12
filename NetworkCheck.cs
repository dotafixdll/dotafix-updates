using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
namespace DotaFix {
static class NetworkCheck {
    static int Main(string[] args) {
        string work=Path.Combine(Path.GetTempPath(),"DotaFixNetworkCheck-"+Guid.NewGuid().ToString("N"));
        try {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;Directory.CreateDirectory(work);
            var t=new GitHubTransport();string file=Path.Combine(work,"update.json");t.Download(Engine.Latest,file,8*1024*1024,null);
            var json=new JavaScriptSerializer{MaxJsonLength=8*1024*1024};var e=json.Deserialize<Envelope>(File.ReadAllText(file));byte[] body=Convert.FromBase64String(e.payload);
            using(var rsa=new RSACryptoServiceProvider()){rsa.PersistKeyInCsp=false;rsa.FromXmlString(File.ReadAllText(args[0]));if(!rsa.VerifyData(body,CryptoConfig.MapNameToOID("SHA256"),Convert.FromBase64String(e.signature)))throw new Exception("Published signature check failed");}
            var m=json.Deserialize<Manifest>(Encoding.UTF8.GetString(body));if(m.version!=args[1])throw new Exception("Unexpected published version");
            var p=m.packages.OrderBy(x=>x.size).First();string asset=Path.Combine(work,"package.zip");t.Download(Engine.Repo+"/releases/download/"+m.tag+"/"+p.name,asset,p.size,null);
            if(new FileInfo(asset).Length!=p.size||Engine.Hash(asset)!=p.sha256)throw new Exception("Published package hash check failed");
            Console.WriteLine("Public GitHub downloads verified without authentication: signed manifest and "+p.name+"; version "+m.version);return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        finally {if(Directory.Exists(work)){foreach(var f in Directory.GetFiles(work))File.Delete(f);Directory.Delete(work);}}
    }
}
}
