using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DotaFix {
static class Publisher {
    static readonly string KeyPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DotaFixPublisher","release-signing.private.xml");
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer {MaxJsonLength=8*1024*1024};
    static int Main(string[] args) {
        try {
            if(args.Length==2&&args[0]=="init-key") { InitKey(args[1]); return 0; }
            if(args.Length==4&&args[0]=="prepare") { Prepare(args[1],args[2],args[3]); return 0; }
            Console.Error.WriteLine("init-key <public-key.xml> | prepare <version> <melonityfix.dll> <release-directory>"); return 2;
        } catch(Exception e) {Console.Error.WriteLine(e.Message);return 1;}
    }
    static RSACryptoServiceProvider OpenKey() {
        if(!File.Exists(KeyPath))throw new IOException("Сначала выполните init-key. Ключ подписи отсутствует.");
        var rsa=new RSACryptoServiceProvider(); rsa.PersistKeyInCsp=false; rsa.FromXmlString(File.ReadAllText(KeyPath)); return rsa;
    }
    static void InitKey(string publicPath) {
        if(!File.Exists(KeyPath)) {
            Directory.CreateDirectory(Path.GetDirectoryName(KeyPath));
            using(var rsa=new RSACryptoServiceProvider(3072)) {rsa.PersistKeyInCsp=false; Engine.AtomicWrite(KeyPath,Encoding.UTF8.GetBytes(rsa.ToXmlString(true)));}
            var user=WindowsIdentity.GetCurrent().User;
            var acl=new FileSecurity(); acl.SetAccessRuleProtection(true,false); acl.SetOwner(user);
            acl.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,AccessControlType.Allow));
            File.SetAccessControl(KeyPath,acl);
        }
        using(var rsa=OpenKey()) Engine.AtomicWrite(publicPath,Encoding.UTF8.GetBytes(rsa.ToXmlString(false)));
        Console.WriteLine("Public key exported; publisher signing key retained in the publisher's local application data.");
    }
    static void Prepare(string version,string dll,string output) {
        if(!Regex.IsMatch(version,"\\A[0-9A-Za-z._-]{1,60}\\z"))throw new ArgumentException("Недопустимая версия.");
        output=Path.GetFullPath(output); Engine.NoLinks(output);
        if(Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())throw new IOException("Папка релиза должна быть пустой.");
        Directory.CreateDirectory(output);
        var manifest=new Manifest{schema=1,version=version,tag="v"+version,sequence=(long)(DateTime.UtcNow-new DateTime(1970,1,1)).TotalMilliseconds,packages=new List<Package>()};
        var validation=new Engine(null,"",@"C:\Melonity",dll,output,()=>false,null);
        AddZip(manifest,output,"dll.zip",new[]{new KeyValuePair<string,string>("dll",Path.GetFullPath(dll))},validation);
        foreach(var group in new[]{"fonts","game_resources","images","scripts","translations"}) {
            string root=Path.Combine(@"C:\Melonity\native",group);
            if(!Directory.Exists(root))throw new IOException("Отсутствует папка "+root);
            var files=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).Select(p=>new KeyValuePair<string,string>("melonity",p));
            AddZip(manifest,output,"native-"+group+".zip",files,validation);
        }
        AddZip(manifest,output,"native-base.zip",new[]{"melonity_states_compat.dll","translations.json"}.Select(n=>new KeyValuePair<string,string>("melonity",Path.Combine(@"C:\Melonity\native",n))),validation);
        byte[] body=Encoding.UTF8.GetBytes(Json.Serialize(manifest)); byte[] signature;
        using(var rsa=OpenKey())signature=rsa.SignData(body,CryptoConfig.MapNameToOID("SHA256"));
        var envelope=new Envelope{payload=Convert.ToBase64String(body),signature=Convert.ToBase64String(signature)};
        Engine.AtomicWrite(Path.Combine(output,"update.json"),Encoding.UTF8.GetBytes(Json.Serialize(envelope)));
        Console.WriteLine("Release "+manifest.tag+": "+manifest.packages.Sum(p=>p.files.Count)+" shared files, "+manifest.packages.Count+" packages.");
        Console.WriteLine("Personal configs, logs, crash reports, and publisher credentials are excluded.");
    }
    static void AddZip(Manifest m,string output,string name,IEnumerable<KeyValuePair<string,string>> sources,Engine validator) {
        var p=new Package{name=name,kind="zip",files=new List<Item>()}; string path=Path.Combine(output,name);
        using(var archive=ZipFile.Open(path,ZipArchiveMode.Create)) foreach(var source in sources) {
            Engine.NoLinks(source.Value);
            if(!File.Exists(source.Value))throw new IOException("Отсутствует файл "+source.Value);
            string relative=source.Key=="dll"?"melonityfix.dll":source.Value.Substring(@"C:\Melonity\".Length).Replace('\\','/');
            var f=new Item{root=source.Key,path=relative}; validator.Resolve(f);
            byte[] data=File.ReadAllBytes(source.Value); f.size=data.LongLength;
            using(var hash=SHA256.Create())f.sha256=Engine.Hex(hash.ComputeHash(data));
            var entry=archive.CreateEntry(relative,CompressionLevel.Optimal); entry.LastWriteTime=new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);
            using(var stream=entry.Open())stream.Write(data,0,data.Length); p.files.Add(f);
        }
        p.size=new FileInfo(path).Length; p.sha256=Engine.Hash(path); m.packages.Add(p);
        Console.WriteLine(name+": "+(p.size/1048576.0).ToString("F1")+" MiB");
    }
}
}
