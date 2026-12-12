using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace DotaFix {
static class Tests {
    static int passed,failed; static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static void Assert(bool b,string text="Assertion failed") { if(!b)throw new Exception(text); }
    static void Fails(Action action) { bool fail=false;try{action();}catch{fail=true;} Assert(fail,"Expected rejection"); }
    static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }
    static string Hash(byte[] b) { using(var h=SHA256.Create())return Engine.Hex(h.ComputeHash(b)); }
    static void Test(string name,Action action) {try{action();passed++;Console.WriteLine("PASS "+name);}catch(Exception e){failed++;Console.WriteLine("FAIL "+name+": "+e);}}
    sealed class Fake : ITransport {
        public readonly Dictionary<string,byte[]> Files=new Dictionary<string,byte[]>(); public int Calls;
        public void Download(string url,string path,long limit,Action<long,long> progress) {Calls++; if(!Files.ContainsKey(url))throw new IOException("Simulated network failure");var b=Files[url];if(b.LongLength>limit)throw new IOException("Size limit");File.WriteAllBytes(path,b);if(progress!=null)progress(b.Length,b.Length);}
    }
    sealed class Fixture : IDisposable {
        public string Root=Path.Combine(Path.GetTempPath(),"DotaFixTests-"+Guid.NewGuid().ToString("N"));
        public readonly Fake Net=new Fake(); public readonly RSACryptoServiceProvider Key=new RSACryptoServiceProvider(2048);
        public Manifest M; public Engine E; public string Dll,Api,Config; public bool Running; public Action<string> Fault;
        public Fixture() {
            Key.PersistKeyInCsp=false;Directory.CreateDirectory(Root);Dll=Path.Combine(Root,"downloads","melonityfix.dll");Api=Path.Combine(Root,"Melonity","native","scripts","api.jsc");Config=Path.Combine(Root,"Melonity","configs","mine.json");
            foreach(var p in new[]{Dll,Api,Config})Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(Dll,"old-dll");File.WriteAllText(Api,"old-api");File.WriteAllText(Config,"personal");
            E=new Engine(Net,Key.ToXmlString(false),Path.Combine(Root,"Melonity"),Dll,Path.Combine(Root,"state"),()=>Running,null,p=>{if(Fault!=null)Fault(p);});
            M=new Manifest{schema=1,version="test-1",tag="vtest-1",sequence=100,packages=new List<Package>()};
            Add("dll.zip",new Item{root="dll",path="melonityfix.dll"},"new-dll");
            Add("scripts.zip",new Item{root="melonity",path="native/scripts/api.jsc"},"new-api");Seal();
        }
        public void Add(string name,Item f,string content) {
            var data=Bytes(content);f.size=data.Length;f.sha256=Hash(data);byte[] archive;
            using(var output=new MemoryStream()) {using(var z=new ZipArchive(output,ZipArchiveMode.Create,true))using(var s=z.CreateEntry(f.path).Open())s.Write(data,0,data.Length);archive=output.ToArray();}
            var p=new Package{name=name,kind="zip",files=new List<Item>{f},size=archive.Length,sha256=Hash(archive)};M.packages.Add(p);Net.Files[Engine.Repo+"/releases/download/"+M.tag+"/"+name]=archive;
        }
        public void Seal() {var b=Bytes(Json.Serialize(M));var sig=Key.SignData(b,CryptoConfig.MapNameToOID("SHA256"));Net.Files[Engine.Latest]=Bytes(Json.Serialize(new Envelope{payload=Convert.ToBase64String(b),signature=Convert.ToBase64String(sig)}));}
        public void Old() {Assert(File.ReadAllText(Dll)=="old-dll");Assert(File.ReadAllText(Api)=="old-api");Assert(File.ReadAllText(Config)=="personal");}
        public void Dispose() {Key.Dispose();var full=Path.GetFullPath(Root);Assert(full.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(full).StartsWith("DotaFixTests-"));if(Directory.Exists(full))Directory.Delete(full,true);}
    }
    static int Main() {
        Test("signed update installs both packages and preserves configs",()=>{using(var f=new Fixture()){var r=f.E.Run();Assert(r.Changed==2);Assert(File.ReadAllText(f.Dll)=="new-dll");Assert(File.ReadAllText(f.Api)=="new-api");Assert(File.ReadAllText(f.Config)=="personal");Assert(!File.Exists(Path.Combine(f.Root,"state","pending.json")));}});
        Test("unchanged files do not download packages again",()=>{using(var f=new Fixture()){f.E.Run();var calls=f.Net.Calls;var r=f.E.Run();Assert(r.Changed==0&&f.Net.Calls==calls+1);}});
        Test("long asset names use a short sibling temporary filename",()=>{using(var f=new Fixture()){var path="native/images/"+new string('a',120)+".bin";f.Add("long.zip",new Item{root="melonity",path=path},"long-name-data");f.Seal();Assert(f.E.Run().Changed==3);Assert(File.ReadAllText(Path.Combine(f.Root,"Melonity",path.Replace('/','\\')))=="long-name-data");}});
        Test("damaged installation is repaired using verified cache",()=>{using(var f=new Fixture()){f.E.Run();File.WriteAllText(f.Api,"damaged");int n=f.Net.Calls;Assert(f.E.Run().Changed==1&&f.Net.Calls==n+1);Assert(File.ReadAllText(f.Api)=="new-api");}});
        Test("signature modification is rejected before any installation",()=>{using(var f=new Fixture()){var e=Json.Deserialize<Envelope>(Encoding.UTF8.GetString(f.Net.Files[Engine.Latest]));var s=Convert.FromBase64String(e.signature);s[0]^=1;e.signature=Convert.ToBase64String(s);f.Net.Files[Engine.Latest]=Bytes(Json.Serialize(e));Fails(()=>f.E.Run());f.Old();Assert(f.Net.Calls==1);}});
        Test("unsigned payload modification is rejected",()=>{using(var f=new Fixture()){var e=Json.Deserialize<Envelope>(Encoding.UTF8.GetString(f.Net.Files[Engine.Latest]));e.payload=Convert.ToBase64String(Bytes("{}"));f.Net.Files[Engine.Latest]=Bytes(Json.Serialize(e));Fails(()=>f.E.Run());f.Old();}});
        Test("package tampering is rejected",()=>{using(var f=new Fixture()){var p=f.M.packages[0];var k=Engine.Repo+"/releases/download/"+f.M.tag+"/"+p.name;f.Net.Files[k][0]^=1;Fails(()=>f.E.Run());f.Old();}});
        Test("file hash tampering is rejected even with a valid package hash",()=>{using(var f=new Fixture()){f.M.packages[0].files[0].sha256=new string('0',64);f.Seal();Fails(()=>f.E.Run());f.Old();}});
        Test("network interruption leaves the installation untouched",()=>{using(var f=new Fixture()){f.Net.Files.Remove(Engine.Repo+"/releases/download/"+f.M.tag+"/scripts.zip");Fails(()=>f.E.Run());f.Old();}});
        Test("running game defers replacement",()=>{using(var f=new Fixture()){f.Running=true;Fails(()=>f.E.Run());f.Old();f.Running=false;Assert(f.E.Run().Changed==2);}});
        Test("replacement failure rolls back every changed file",()=>{using(var f=new Fixture()){f.Fault=p=>{if(p==f.Api)throw new IOException("Disk fault");};Fails(()=>f.E.Run());f.Old();Assert(!File.Exists(Path.Combine(f.Root,"state","pending.json")));}});
        Test("game starting during apply rolls back",()=>{using(var f=new Fixture()){f.Fault=p=>{f.Running=true;};Fails(()=>f.E.Run());f.Old();}});
        Test("locked file prevents installation before any replacement",()=>{using(var f=new Fixture()){using(var s=new FileStream(f.Api,FileMode.Open,FileAccess.Read,FileShare.Read)){Fails(()=>f.E.Run());}f.Old();}});
        Test("newly created files are removed by rollback",()=>{using(var f=new Fixture()){File.Delete(f.Dll);f.Fault=p=>{throw new IOException("Fault");};Fails(()=>f.E.Run());Assert(!File.Exists(f.Dll));Assert(File.ReadAllText(f.Api)=="old-api");}});
        Test("downgrade sequence is rejected",()=>{using(var f=new Fixture()){Directory.CreateDirectory(Path.Combine(f.Root,"state"));File.WriteAllText(Path.Combine(f.Root,"state","installed.json"),Json.Serialize(new InstallState{sequence=101,version="newer"}));Fails(()=>f.E.Run());f.Old();}});
        Test("duplicate destination with different case is rejected",()=>{using(var f=new Fixture()){f.Add("extra.zip",new Item{root="melonity",path="native/scripts/API.jsc"},"bad");f.Seal();Fails(()=>f.E.Run());f.Old();Assert(f.Net.Calls==1);}});
        foreach(var path in new[]{"native/scripts/../../configs/mine.json","native/scripts/evil:ads","native/scripts/CON","native/scripts/bad.","native/scripts//a","native/scripts/..\\..\\mine","configs/mine.json","native/logs/a.log","native/compat/reserved.bin","native/.sentry-native/report"}) {
            var candidate=path;Test("forbidden path: "+candidate,()=>{using(var f=new Fixture()){f.M.packages[1].files[0].path=candidate;f.Seal();Fails(()=>f.E.Run());f.Old();Assert(f.Net.Calls==1);}});
        }
        Test("archive content outside the manifest is rejected",()=>{using(var f=new Fixture()){var k=Engine.Repo+"/releases/download/"+f.M.tag+"/scripts.zip";byte[] extra;using(var m=new MemoryStream()){using(var z=new ZipArchive(m,ZipArchiveMode.Create,true)){using(var s=z.CreateEntry("native/scripts/api.jsc").Open()){var b=Bytes("new-api");s.Write(b,0,b.Length);}using(var s=z.CreateEntry("../evil").Open())s.WriteByte(1);}extra=m.ToArray();}f.Net.Files[k]=extra;f.M.packages[1].size=extra.Length;f.M.packages[1].sha256=Hash(extra);f.Seal();Fails(()=>f.E.Run());f.Old();}});
        Test("interrupted transaction is recovered before network access",()=>{using(var f=new Fixture()){string backup=Path.Combine(f.Root,"state","rollback");Directory.CreateDirectory(backup);File.Copy(f.Dll,Path.Combine(backup,"0.bak"));var j=new Journal{committed=false,changes=new List<Change>{new Change{root="dll",path="melonityfix.dll",before=Engine.Hash(f.Dll),after=Hash(Bytes("new-dll")),backup="0.bak"}}};File.WriteAllText(f.Dll,"new-dll");File.WriteAllText(Path.Combine(f.Root,"state","pending.json"),Json.Serialize(j));f.Net.Files.Clear();Fails(()=>f.E.Run());f.Old();Assert(!File.Exists(Path.Combine(f.Root,"state","pending.json")));}});
        Test("recovery refuses to overwrite an unrelated newer file",()=>{using(var f=new Fixture()){string backup=Path.Combine(f.Root,"state","rollback");Directory.CreateDirectory(backup);File.Copy(f.Dll,Path.Combine(backup,"0.bak"));var j=new Journal{changes=new List<Change>{new Change{root="dll",path="melonityfix.dll",before=Engine.Hash(f.Dll),after=Hash(Bytes("new-dll")),backup="0.bak"}}};File.WriteAllText(f.Dll,"another-new-version");File.WriteAllText(Path.Combine(f.Root,"state","pending.json"),Json.Serialize(j));Fails(()=>f.E.Run());Assert(File.ReadAllText(f.Dll)=="another-new-version");Assert(File.Exists(Path.Combine(f.Root,"state","pending.json")));}});
        Console.WriteLine("Passed: "+passed+"; failed: "+failed);return failed==0?0:1;
    }
}
}
