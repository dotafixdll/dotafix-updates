using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DotaFix {
class Settings { public string dllPath; }
static class Program {
    [STAThread] static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--self-check") {
            using(var rsa=new System.Security.Cryptography.RSACryptoServiceProvider()) {rsa.PersistKeyInCsp=false;rsa.FromXmlString(Key());if(rsa.KeySize<2048)throw new Exception("Invalid public key");}
            Application.EnableVisualStyles(); using(var form=new MainForm()) {var handle=form.Handle;} return;
        }
        bool first; using(var mutex=new Mutex(true,"Local\\DotaFix.Loader",out first)) {
            if(!first) { MessageBox.Show("DotaFix Loader уже запущен."); return; }
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
    public static string Key() { using(var s=typeof(Program).Assembly.GetManifestResourceStream("DotaFix.PublicKey")) using(var r=new StreamReader(s)) return r.ReadToEnd(); }
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id,uint flags,IntPtr token,out IntPtr path);
    public static string Downloads() {
        IntPtr p; if(SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"),0,IntPtr.Zero,out p)==0) { try{return Marshal.PtrToStringUni(p);}finally{Marshal.FreeCoTaskMem(p);} }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    }
}
sealed class MainForm : Form {
    readonly string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DotaFix");
    readonly Label status=new Label(),version=new Label(),location=new Label();
    readonly ProgressBar progress=new ProgressBar(); readonly Button update=new Button(),choose=new Button(),folder=new Button();
    readonly JavaScriptSerializer json=new JavaScriptSerializer(); string dll; bool busy;
    public MainForm() {
        Text="DotaFix Loader"; ClientSize=new Size(570,310); MinimumSize=Size; MaximumSize=Size;
        FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false; StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(25,29,36); ForeColor=Color.White; Font=new Font("Segoe UI",10);
        var title=new Label{Text="DotaFix",Font=new Font("Segoe UI",25,FontStyle.Bold),Location=new Point(24,16),Size=new Size(300,52),ForeColor=Color.FromArgb(255,24,112)};
        var subtitle=new Label{Text="Автоматическое обновление DLL и файлов Melonity",Location=new Point(26,73),Size=new Size(520,25),ForeColor=Color.Silver};
        version.SetBounds(26,110,520,24); status.SetBounds(26,141,520,45); status.Text="Готов к проверке обновлений";
        progress.SetBounds(26,192,518,12); location.SetBounds(26,216,518,25); location.AutoEllipsis=true; location.ForeColor=Color.Silver;
        update.SetBounds(26,256,190,34); update.Text="Обновить";
        choose.SetBounds(228,256,156,34); choose.Text="Путь к DLL…";
        folder.SetBounds(396,256,148,34); folder.Text="Открыть папку";
        foreach(var b in new[]{update,choose,folder}) { b.FlatStyle=FlatStyle.Flat; b.BackColor=Color.FromArgb(43,49,59); b.ForeColor=Color.White; b.FlatAppearance.BorderSize=0; }
        update.BackColor=Color.FromArgb(237,20,104);
        Controls.AddRange(new Control[]{title,subtitle,version,status,progress,location,update,choose,folder});
        dll=Path.Combine(Program.Downloads(),"melonityfix.dll");
        try { var p=Path.Combine(data,"settings.json"); if(File.Exists(p)) { var s=json.Deserialize<Settings>(File.ReadAllText(p)); if(s!=null&&!String.IsNullOrEmpty(s.dllPath)) dll=Path.GetFullPath(s.dllPath); } } catch { }
        location.Text=dll; RefreshVersion();
        update.Click+=async delegate { await RunUpdateAsync(); };
        choose.Click+=delegate {
            using(var dialog=new SaveFileDialog{Title="Расположение melonityfix.dll",FileName="melonityfix.dll",Filter="DLL (*.dll)|*.dll",InitialDirectory=Path.GetDirectoryName(dll),OverwritePrompt=false}) {
                if(dialog.ShowDialog()!=DialogResult.OK) return;
                try { Engine.NoLinks(data); Directory.CreateDirectory(data); Engine.NoLinks(dialog.FileName); dll=Path.GetFullPath(dialog.FileName); Engine.AtomicWrite(Path.Combine(data,"settings.json"),Encoding.UTF8.GetBytes(json.Serialize(new Settings{dllPath=dll}))); location.Text=dll; }
                catch(Exception e) { MessageBox.Show(this,e.Message,"Не удалось сохранить путь"); }
            }
        };
        folder.Click+=delegate { var p=Path.GetDirectoryName(dll); if(Directory.Exists(p)) Process.Start(new ProcessStartInfo("explorer.exe","\""+p+"\""){UseShellExecute=true}); };
        FormClosing+=delegate(object s,FormClosingEventArgs e) { if(busy) { e.Cancel=true; status.Text="Дождитесь завершения текущего обновления."; } };
        Shown+=async delegate { await RunUpdateAsync(); };
    }
    Engine MakeEngine() {
        return new Engine(new GitHubTransport(),Program.Key(),@"C:\Melonity",dll,data,()=>Process.GetProcessesByName("dota2").Length>0,
            (s,p)=> { if(!IsDisposed&&IsHandleCreated) BeginInvoke((Action)(()=> {status.Text=s;progress.Value=Math.Max(0,Math.Min(100,p));})); });
    }
    void RefreshVersion() { try{version.Text="Версия файлов: "+MakeEngine().State().version;}catch{version.Text="Версия файлов: не установлена";} }
    async Task RunUpdateAsync() {
        if(busy)return; busy=true; update.Enabled=false; choose.Enabled=false; progress.Value=0;
        try { var result=await Task.Run(()=>MakeEngine().Run()); status.Text=result.Changed==0?"Установлена последняя версия. Можно запускать игру.":"Обновление установлено. Можно запускать игру."; progress.Value=100; RefreshVersion(); }
        catch(WebException e) { var response=e.Response as HttpWebResponse; status.Text=response!=null&&response.StatusCode==HttpStatusCode.NotFound?"Первый релиз ещё не опубликован.":"Не удалось загрузить обновление. Проверьте подключение и повторите."; }
        catch(UnauthorizedAccessException) { status.Text="Нет доступа к файлам. Закройте инжектор и проверьте права на папку."; }
        catch(Exception e) { status.Text=e.Message; MessageBox.Show(this,e.Message,"DotaFix — обновление не завершено",MessageBoxButtons.OK,MessageBoxIcon.Information); }
        finally { busy=false; update.Enabled=true; choose.Enabled=true; }
    }
}
}
