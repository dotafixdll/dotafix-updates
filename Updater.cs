using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DotaFix {
public class Envelope { public string payload; public string signature; }
public class Item { public string root; public string path; public long size; public string sha256; }
public class Package { public string name; public string kind; public long size; public string sha256; public List<Item> files; }
public class Manifest { public int schema; public long sequence; public string version; public string tag; public List<Package> packages; }
public class InstallState { public string version; public long sequence; }
public class Change { public string root; public string path; public string before; public string after; public string backup; }
public class Journal { public bool committed; public InstallState state; public List<Change> changes; }
public class UpdateResult { public string Version; public int Changed; }
public interface ITransport { void Download(string url,string path,long limit,Action<long,long> progress); }
public sealed class GitHubTransport : ITransport {
    public void Download(string url,string path,long limit,Action<long,long> progress) {
        var req=(HttpWebRequest)WebRequest.Create(url);
        req.UserAgent="DotaFix-Loader/1.0"; req.Timeout=30000; req.ReadWriteTimeout=60000;
        using(var response=(HttpWebResponse)req.GetResponse()) {
            var host=response.ResponseUri.Host;
            if(response.ResponseUri.Scheme!="https" || !(host=="github.com" || host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Недопустимый адрес загрузки.");
            if(response.ContentLength>limit) throw new IOException("Размер загрузки превышает допустимый.");
            using(var src=response.GetResponseStream()) using(var dst=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                byte[] buffer=new byte[131072]; long total=0; int n;
                while((n=src.Read(buffer,0,buffer.Length))>0) {
                    total+=n; if(total>limit) throw new IOException("Превышен размер пакета.");
                    dst.Write(buffer,0,n); if(progress!=null) progress(total,response.ContentLength);
                }
                dst.Flush(true);
            }
        }
    }
}
public sealed class Engine {
    public const string Repo="https://github.com/dotafixdll/dotafix-updates";
    public const string Latest=Repo+"/releases/latest/download/update.json";
    public readonly string MelonityRoot,DllPath,DataRoot;
    readonly ITransport transport; readonly string publicKey; readonly Func<bool> gameRunning;
    readonly Action<string,int> report; readonly Action<string> afterReplace;
    readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=8*1024*1024, RecursionLimit=32 };
    string Work { get { return Path.Combine(DataRoot,"work"); } }
    string Backup { get { return Path.Combine(DataRoot,"rollback"); } }
    string JournalPath { get { return Path.Combine(DataRoot,"pending.json"); } }
    string StatePath { get { return Path.Combine(DataRoot,"installed.json"); } }
    public Engine(ITransport t,string key,string root,string dll,string data,Func<bool> running,Action<string,int> log,Action<string> fault=null) {
        transport=t; publicKey=key; MelonityRoot=Path.GetFullPath(root); DllPath=Path.GetFullPath(dll);
        DataRoot=Path.GetFullPath(data); gameRunning=running; report=log??delegate{}; afterReplace=fault;
    }
    public static string Hash(string path) { using(var s=File.OpenRead(path)) using(var h=SHA256.Create()) return Hex(h.ComputeHash(s)); }
    public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-","").ToLowerInvariant(); }
    public static bool IsHash(string s) { return s!=null && Regex.IsMatch(s,"\\A[0-9a-f]{64}\\z"); }
    static void Check(bool yes,string message) { if(!yes) throw new InvalidDataException(message); }
    public static void NoLinks(string path) {
        var p=Path.GetFullPath(path);
        while(!String.IsNullOrEmpty(p)) {
            if(File.Exists(p)||Directory.Exists(p)) Check((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"Путь содержит ссылку или junction: "+p);
            p=Path.GetDirectoryName(p);
        }
    }
    public string Resolve(Item f) {
        Check(f!=null,"Пустой элемент обновления.");
        if(f.root=="dll") { Check(f.path=="melonityfix.dll","Недопустимое имя DLL."); NoLinks(DllPath); return DllPath; }
        Check(f.root=="melonity" && !String.IsNullOrEmpty(f.path),"Недопустимая папка обновления.");
        string[] parts=f.path.Split('/');
        Check(parts.Length>=2 && parts[0]=="native","Обновление может менять только общие файлы native.");
        foreach(var part in parts) {
            Check(part.Length>0 && part!="." && part!=".." && part.TrimEnd(' ','.')==part && part.IndexOfAny(Path.GetInvalidFileNameChars())<0,"Недопустимый путь в обновлении.");
            Check(!Regex.IsMatch(part,"\\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\\.|$)",RegexOptions.IgnoreCase),"Зарезервированное имя файла.");
        }
        var group=parts[1];
        Check((parts.Length==2 && (group=="translations.json" || group=="melonity_states_compat.dll")) ||
              (parts.Length>=3 && new[]{"fonts","game_resources","images","scripts","translations"}.Contains(group)),"Этот путь не относится к общим файлам.");
        var result=Path.GetFullPath(Path.Combine(MelonityRoot,f.path.Replace('/',Path.DirectorySeparatorChar)));
        Check(result.StartsWith(MelonityRoot.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase),"Путь выходит за папку Melonity.");
        NoLinks(result); return result;
    }
    void PrepareDir(string p) { NoLinks(p); Directory.CreateDirectory(p); }
    void CleanOwned(string p) {
        var full=Path.GetFullPath(p);
        Check(full==Path.Combine(DataRoot,"work") || full==Path.Combine(DataRoot,"rollback"),"Удаление вне служебной папки запрещено.");
        NoLinks(full);
        if(!Directory.Exists(full)) return;
        // Check the entire tree before deleting anything. Never follow junctions.
        var dirs=new Stack<string>(); var seen=new List<string>(); dirs.Push(full);
        while(dirs.Count>0) { var d=dirs.Pop(); NoLinks(d); seen.Add(d); foreach(var f in Directory.GetFiles(d)) NoLinks(f); foreach(var sub in Directory.GetDirectories(d)) { NoLinks(sub); dirs.Push(sub); } }
        foreach(var d in seen) foreach(var f in Directory.GetFiles(d)) File.Delete(f);
        for(int i=seen.Count-1;i>=0;i--) Directory.Delete(seen[i]);
    }
    public static void AtomicWrite(string path,byte[] data) {
        NoLinks(path); var temp=path+".tmp-"+Guid.NewGuid().ToString("N");
        try { using(var s=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { s.Write(data,0,data.Length); s.Flush(true); }
            if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    void Save(string p,object value) { AtomicWrite(p,Encoding.UTF8.GetBytes(json.Serialize(value))); }
    public InstallState State() { return File.Exists(StatePath)?json.Deserialize<InstallState>(File.ReadAllText(StatePath)):new InstallState{version="не установлена",sequence=0}; }
    Manifest Verify(byte[] envelope) {
        Check(envelope.Length<=8*1024*1024,"Список обновлений слишком велик.");
        var e=json.Deserialize<Envelope>(Encoding.UTF8.GetString(envelope)); Check(e!=null && e.payload!=null && e.signature!=null,"Неверный формат обновления.");
        byte[] payload=Convert.FromBase64String(e.payload),sig=Convert.FromBase64String(e.signature);
        using(var rsa=new RSACryptoServiceProvider()) { rsa.PersistKeyInCsp=false; rsa.FromXmlString(publicKey); Check(rsa.VerifyData(payload,CryptoConfig.MapNameToOID("SHA256"),sig),"Подпись обновления не прошла проверку."); }
        var m=json.Deserialize<Manifest>(Encoding.UTF8.GetString(payload));
        Check(m!=null && m.schema==1 && m.sequence>0 && m.packages!=null && m.packages.Count>0 && m.packages.Count<=32,"Неподдерживаемое обновление.");
        Check(m.version!=null && Regex.IsMatch(m.version,"\\A[0-9A-Za-z._-]{1,64}\\z") && m.tag!=null && Regex.IsMatch(m.tag,"\\A[0-9A-Za-z._-]{1,80}\\z"),"Неверная версия.");
        Check(m.sequence>=State().sequence,"Сервер предлагает более старое обновление.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase); var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total=0; int count=0;
        foreach(var p in m.packages) {
            Check(p!=null && p.name!=null && Regex.IsMatch(p.name,"\\A[0-9A-Za-z._-]{1,80}\\z") && names.Add(p.name),"Повторяющийся или неверный пакет.");
            Check((p.kind=="file" || p.kind=="zip") && p.size>0 && p.size<2147483648L && IsHash(p.sha256) && p.files!=null && p.files.Count>0,"Неверный пакет.");
            if(p.kind=="file") Check(p.files.Count==1,"Неверный одиночный файл.");
            foreach(var f in p.files) {
                Check(f!=null && f.size>=0 && f.size<2147483648L && IsHash(f.sha256),"Неверное описание файла.");
                Check(paths.Add(Resolve(f)),"Один файл указан несколько раз."); total+=f.size; count++;
                if(p.kind=="file") Check(f.size==p.size && f.sha256==p.sha256,"Контрольные суммы DLL не совпадают.");
            }
        }
        Check(count<=10000 && total<=8L*1024*1024*1024,"Превышен размер установки."); return m;
    }
    bool Matches(string p,Item f) { return File.Exists(p) && new FileInfo(p).Length==f.size && Hash(p)==f.sha256; }
    void CopyAtomic(string from,string target) {
        NoLinks(target); PrepareDir(Path.GetDirectoryName(target));
        var temp=Path.Combine(Path.GetDirectoryName(target),".df-"+Guid.NewGuid().ToString("N"));
        try { File.Copy(from,temp,false); using(var s=new FileStream(temp,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) s.Flush(true);
            if(File.Exists(target)) File.Replace(temp,target,null); else File.Move(temp,target);
        } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    void WriteState(InstallState s) { Save(StatePath,s); }
    void Rollback(Journal j) {
        Check(j!=null && j.changes!=null && j.changes.Count<=10000,"Повреждён журнал восстановления.");
        foreach(var c in j.changes.AsEnumerable().Reverse()) {
            var target=Resolve(new Item{root=c.root,path=c.path});
            Check(c.backup!=null && Regex.IsMatch(c.backup,"\\A[0-9]+\\.bak\\z") && IsHash(c.after) && (c.before==null||IsHash(c.before)),"Повреждён журнал восстановления.");
            string present=File.Exists(target)?Hash(target):null;
            if(present==c.before) continue;
            Check(present==null || present==c.after,"Файл изменён после сбоя; автоматический откат остановлен: "+target);
            if(c.before==null) { if(File.Exists(target)) File.Delete(target); }
            else { string saved=Path.Combine(Backup,c.backup); Check(File.Exists(saved)&&Hash(saved)==c.before,"Резервная копия повреждена."); CopyAtomic(saved,target); }
        }
    }
    void Recover() {
        if(!File.Exists(JournalPath)) return;
        Check(!gameRunning(),"Для восстановления предыдущего обновления закройте Dota 2.");
        var j=json.Deserialize<Journal>(File.ReadAllText(JournalPath));
        if(j.committed) { Check(j.state!=null,"Повреждён журнал."); WriteState(j.state); }
        else { report("Восстановление после прерванного обновления…",0); Rollback(j); }
        File.Delete(JournalPath);
    }
    public UpdateResult Run() {
        PrepareDir(DataRoot); Recover(); CleanOwned(Work); PrepareDir(Work);
        report("Проверка обновлений…",0); string envPath=Path.Combine(Work,"update.json");
        transport.Download(Latest,envPath,8*1024*1024,null); var m=Verify(File.ReadAllBytes(envPath));
        var changed=m.packages.SelectMany(p=>p.files).Where(f=>!Matches(Resolve(f),f)).ToList();
        if(changed.Count==0) { WriteState(new InstallState{version=m.version,sequence=m.sequence}); CleanOwned(Work); return new UpdateResult{Version=m.version,Changed=0}; }
        var staged=new Dictionary<Item,string>(); string downloads=Path.Combine(DataRoot,"downloads"); PrepareDir(downloads);
        int packageIndex=0; var needed=m.packages.Where(p=>p.files.Any(changed.Contains)).ToList();
        foreach(var p in needed) {
            packageIndex++; string cached=Path.Combine(downloads,p.name); NoLinks(cached);
            if(!File.Exists(cached)||new FileInfo(cached).Length!=p.size||Hash(cached)!=p.sha256) {
                string part=cached+".partial"; NoLinks(part); if(File.Exists(part)) File.Delete(part);
                int idx=packageIndex; report("Загрузка "+p.name+"…",0);
                try { transport.Download(Repo+"/releases/download/"+m.tag+"/"+p.name,part,p.size,(done,total)=>report("Загрузка "+p.name+" ("+idx+"/"+needed.Count+")",(int)Math.Min(100,done*100/p.size)));
                    Check(new FileInfo(part).Length==p.size && Hash(part)==p.sha256,"Повреждён пакет "+p.name);
                    if(File.Exists(cached)) File.Replace(part,cached,null); else File.Move(part,cached);
                } finally { if(File.Exists(part)) File.Delete(part); }
            }
            if(p.kind=="file") { staged[p.files[0]]=cached; continue; }
            var expected=p.files.ToDictionary(f=>f.path,StringComparer.OrdinalIgnoreCase); var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using(var archive=ZipFile.OpenRead(cached)) {
                Check(archive.Entries.Count==p.files.Count,"Состав архива не совпадает со списком.");
                foreach(var entry in archive.Entries) {
                    Check(expected.ContainsKey(entry.FullName) && seen.Add(entry.FullName),"Неожиданный файл в архиве."); var f=expected[entry.FullName];
                    Check(entry.Length==f.size,"Неверный размер файла в архиве."); if(!changed.Contains(f)) continue;
                    string to=Path.Combine(Work,staged.Count.ToString()+".stage");
                    using(var input=entry.Open()) using(var output=new FileStream(to,FileMode.CreateNew)) {
                        byte[] b=new byte[131072]; int n; long done=0;
                        while((n=input.Read(b,0,b.Length))>0) { done+=n; Check(done<=f.size,"Превышен размер распакованного файла."); output.Write(b,0,n); }
                        Check(done==f.size,"Неполный файл в архиве."); output.Flush(true);
                    }
                    Check(Hash(to)==f.sha256,"Контрольная сумма файла не совпадает."); staged[f]=to;
                }
            }
        }
        Check(staged.Count==changed.Count,"Не все файлы подготовлены.");
        Check(!gameRunning(),"Обновление загружено. Закройте Dota 2 и инжектор, затем нажмите «Обновить» ещё раз.");
        report("Подготовка резервной копии…",0); CleanOwned(Backup); PrepareDir(Backup);
        var journal=new Journal{state=new InstallState{version=m.version,sequence=m.sequence},changes=new List<Change>()};
        foreach(var f in changed) {
            string target=Resolve(f); PrepareDir(Path.GetDirectoryName(target));
            var c=new Change{root=f.root,path=f.path,after=f.sha256,backup=journal.changes.Count+".bak"};
            if(File.Exists(target)) {
                using(var locked=new FileStream(target,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { }
                c.before=Hash(target); string b=Path.Combine(Backup,c.backup); File.Copy(target,b,false); Check(Hash(b)==c.before,"Не удалось проверить резервную копию.");
            }
            journal.changes.Add(c);
        }
        Save(JournalPath,journal);
        try {
            for(int i=0;i<changed.Count;i++) {
                Check(!gameRunning(),"Dota запущена во время обновления.");
                var f=changed[i]; var c=journal.changes[i]; string target=Resolve(f);
                Check((File.Exists(target)?Hash(target):null)==c.before,"Файл изменился во время обновления: "+f.path);
                report("Установка файлов…",(i+1)*100/changed.Count); CopyAtomic(staged[f],target); Check(Matches(target,f),"Проверка установленного файла не прошла.");
                if(afterReplace!=null) afterReplace(target);
            }
        } catch { Rollback(journal); File.Delete(JournalPath); throw; }
        journal.committed=true; Save(JournalPath,journal); WriteState(journal.state); File.Delete(JournalPath); CleanOwned(Work);
        return new UpdateResult{Version=m.version,Changed=changed.Count};
    }
}
}
