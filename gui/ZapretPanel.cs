
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Program {
 [STAThread] static void Main(string[] args) {
  ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
  Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
  if(args.Contains("--self-test")) { PanelApp.SelfTest(); return; }
  if(args.Contains("--verify-download")) {
   string folder=Path.GetDirectoryName(Application.ExecutablePath);
   Engine.Cache=Path.Combine(folder,"verify-flowseal");
   try {
    var result=Engine.Fetch();
    foreach(var name in result.Profiles())Engine.QuietProfile(File.ReadAllText(Path.Combine(result.Root,name)));
    File.WriteAllText(Path.Combine(folder,"verify-result.txt"),result.Tag+" | quiet profiles: "+result.Profiles().Length);
   }catch(Exception e){File.WriteAllText(Path.Combine(folder,"verify-result.txt"),e.ToString());Environment.ExitCode=1;}
   return;
  }
  Application.Run(new PanelApp());
 }
}
sealed class Job : IDisposable {
 [DllImport("kernel32", SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr a,string n);
 [DllImport("kernel32", SetLastError=true)] static extern bool SetInformationJobObject(IntPtr j,int c,IntPtr p,uint length);
 [DllImport("kernel32", SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr j,IntPtr p);
 [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
 [StructLayout(LayoutKind.Sequential)] struct Basic {
  public long a,b; public uint flags; public UIntPtr c,d; public uint e; public UIntPtr f; public uint g,h;
 }
 [StructLayout(LayoutKind.Sequential)] struct Extended {
  public Basic basic; public ulong a,b,c,d,e,f; public UIntPtr g,h,i,k;
 }
 IntPtr h;
 public string Runner;
 public Job() {
  h=CreateJobObject(IntPtr.Zero,null);
  if(h==IntPtr.Zero) throw new InvalidOperationException("Не удалось создать группу процессов.");
  var x=new Extended(); x.basic.flags=0x2000;
  int n=Marshal.SizeOf(x); var p=Marshal.AllocHGlobal(n);
  try { Marshal.StructureToPtr(x,p,false); if(!SetInformationJobObject(h,9,p,(uint)n)) { Dispose(); throw new InvalidOperationException("Не удалось настроить остановку профиля."); } }
  finally { Marshal.FreeHGlobal(p); }
 }
 public void Add(Process p) {
  if(!AssignProcessToJobObject(h,p.Handle)) throw new InvalidOperationException("Windows не разрешила отслеживать дочерний процесс.");
 }
 public void Dispose() { if(h!=IntPtr.Zero) { CloseHandle(h); h=IntPtr.Zero; } if(Runner!=null){try{File.Delete(Runner);}catch(IOException){}catch(UnauthorizedAccessException){}} }
}
sealed class Engine {
 public string Root, Tag;
 static readonly Regex TagPattern=new Regex(@"^2\.\d{1,4}\.\d{1,4}$");
 static readonly Regex ProfilePattern=new Regex(@"^general(?: \([A-Za-z0-9 _.-]{1,60}\))?\.bat$",RegexOptions.IgnoreCase);
 public static string Cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ZapretPanel","Flowseal");
 public static readonly string ReleasePage="https://github.com/Flowseal/zapret-discord-youtube/releases";
 public string[] Profiles() { return Directory.GetFiles(Root,"*.bat").Select(Path.GetFileName).Where(x=>ProfilePattern.IsMatch(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(); }
 static bool Valid(string d) {
  return File.Exists(Path.Combine(d,"service.bat")) && File.Exists(Path.Combine(d,@"bin\winws2.exe")) &&
   File.Exists(Path.Combine(d,@"lua\zapret-lib.lua")) && Directory.Exists(Path.Combine(d,"lists")) &&
   Directory.GetFiles(d,"*.bat").Select(Path.GetFileName).Any(x=>ProfilePattern.IsMatch(x));
 }
 public static Engine ReadCache() {
  if(!Directory.Exists(Cache)) return null;
  return Directory.GetDirectories(Cache).Select(x=>Path.GetFileName(x)).Where(x=>TagPattern.IsMatch(x))
   .OrderByDescending(x=>new Version(x)).Select(x=>new Engine {Root=Path.Combine(Cache,x),Tag=x})
   .FirstOrDefault(x=>File.Exists(x.Root+".verified") && Valid(x.Root));
 }
 static WebClient Client() {
  var w=new LimitedWebClient(); w.Headers[HttpRequestHeader.UserAgent]="ZapretPanel/0.1";
  return w;
 }
 sealed class LimitedWebClient : WebClient {
  protected override WebRequest GetWebRequest(Uri address) { var w=base.GetWebRequest(address); w.Timeout=12000; var h=w as HttpWebRequest; if(h!=null)h.ReadWriteTimeout=12000; return w; }
 }
 internal static Dictionary<string,object> FindAsset(Dictionary<string,object> release,string name) {
  return ((System.Collections.IEnumerable)release["assets"]).Cast<object>().OfType<Dictionary<string,object>>().Single(x=>(string)x["name"]==name);
 }
 public static Engine Fetch() {
  string api="https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";
  Dictionary<string,object> release;
  using(var w=Client()) release=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(w.DownloadString(api));
  var tag=(string)release["tag_name"];
  if(!TagPattern.IsMatch(tag) || (bool)release["prerelease"] || (bool)release["draft"]) throw new InvalidOperationException("У последнего релиза формат, который эта версия панели не поддерживает.");
  var old=ReadCache(); if(old!=null && new Version(old.Tag)>=new Version(tag)) return old;
  var name="zapret-discord-youtube-"+tag+".zip";
  var asset=FindAsset(release,name);
  string url="https://github.com/Flowseal/zapret-discord-youtube/releases/download/"+tag+"/"+name;
  if((string)asset["browser_download_url"]!=url) throw new InvalidDataException("Ссылка на архив не совпала с официальной.");
  object sha;
  var hash=asset.TryGetValue("digest",out sha) ? sha as string : null;
  if(hash==null || !Regex.IsMatch(hash,@"^sha256:[a-f0-9]{64}$",RegexOptions.IgnoreCase)) throw new InvalidDataException("GitHub не предоставил SHA-256 архива.");
  var size=Convert.ToInt64(asset["size"]);
  if(size<1 || size>30*1024*1024) throw new InvalidDataException("Неожиданный размер архива.");
  Directory.CreateDirectory(Cache);
  string stage=Path.Combine(Cache,"pending-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(stage);
  string zip=Path.Combine(stage,"payload.zip");
  try {
   using(var w=Client()) w.DownloadFile(url,zip);
   if(new FileInfo(zip).Length!=size) throw new InvalidDataException("Размер загруженного архива не совпал.");
   using(var s=File.OpenRead(zip)) using(var h=SHA256.Create())
    if(!String.Equals("sha256:"+BitConverter.ToString(h.ComputeHash(s)).Replace("-",""),hash,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Контрольная сумма архива не совпала.");
   var payload=Path.Combine(stage,"files");
   Extract(zip,payload);
   var root=Valid(payload)?payload:Directory.GetDirectories(payload).SingleOrDefault(Valid);
   if(root==null) throw new InvalidDataException("В архиве отсутствуют обязательные файлы Flowseal 2.x.");
   var dest=Path.Combine(Cache,tag);
   if(Directory.Exists(dest)) {
    if(File.Exists(dest+".verified") && Valid(dest)) return new Engine {Root=dest,Tag=tag};
    throw new IOException("Версия уже есть в папке, но не отмечена как проверенная.");
   }
   Directory.Move(root,dest);
   File.WriteAllText(dest+".verified",hash);
   return new Engine { Root=dest,Tag=tag };
  } finally { if(Directory.Exists(stage)) Directory.Delete(stage,true); }
 }
 internal static void Extract(string zip,string dir) {
  Directory.CreateDirectory(dir);
  string prefix=Path.GetFullPath(dir)+Path.DirectorySeparatorChar;
  using(var stream=File.OpenRead(zip)) using(var z=new ZipArchive(stream,ZipArchiveMode.Read)) {
   if(z.Entries.Count>2500 || z.Entries.Sum(e=>e.Length)>100*1024*1024) throw new InvalidDataException("Архив слишком большой.");
   foreach(var e in z.Entries) {
    var parts=e.FullName.Split(new[]{'/','\\'},StringSplitOptions.RemoveEmptyEntries);
    if(parts.Length==0 || e.FullName.StartsWith("/") || e.FullName.StartsWith("\\") || parts.Any(x=>x==".." || x=="." || x.EndsWith(".") || x.EndsWith(" ") || x.IndexOf(':')>=0)) throw new InvalidDataException("Небезопасный путь в архиве.");
    var p=Path.GetFullPath(Path.Combine(dir,Path.Combine(parts)));
    if(!p.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Файл выходит за папку распаковки.");
    if(e.Name.Length==0) Directory.CreateDirectory(p);
    else { Directory.CreateDirectory(Path.GetDirectoryName(p)); using(var src=e.Open()) using(var dst=new FileStream(p,FileMode.CreateNew)) src.CopyTo(dst); }
   }
  }
 }
 public static bool ExternalRunning() {
  return Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2")).Any(p=>{using(p)return !p.HasExited;});
 }
 static readonly Regex StartLine = new Regex(@"(?im)^([ \t]*)start[ \t]+""[^""\r\n]*""[ \t]+/min[ \t]+(?=""%BIN%winws2\.exe"")");
 internal static string QuietProfile(string original) {
  if(StartLine.Matches(original).Count!=1)throw new InvalidDataException("Профиль имеет неизвестный формат тихого запуска.");
  return StartLine.Replace(original,"$1start \"\" /b ",1);
 }
 public Job Start(string profile) {
  if(!Profiles().Contains(profile,StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Профиль отсутствует.");
  if(ExternalRunning()) throw new InvalidOperationException("Уже работает другая копия Zapret. Панель её не останавливает.");
  var job=new Job(); Process p=null;
  try {
   var actual=profile;
   var source=File.ReadAllText(Path.Combine(Root,profile));
   if(File.Exists(Path.Combine(Root,@"bin\winws2.exe"))){
    actual=".panel-"+Guid.NewGuid().ToString("N")+".cmd";
    job.Runner=Path.Combine(Root,actual);
    File.WriteAllText(job.Runner,QuietProfile(source),new UTF8Encoding(false));
   }
   var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /q /c \"set /p ZP_GATE= & call \"%ZP_PROFILE%\"\"") {
    UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, WorkingDirectory=Root
   };
   info.EnvironmentVariables["ZP_PROFILE"]=actual;
   info.EnvironmentVariables["NO_UPDATE_CHECK"]="1";
   p=Process.Start(info);
   try {job.Add(p);} catch {if(!p.HasExited)p.Kill(); throw;}
   p.StandardInput.WriteLine("go"); p.StandardInput.Close();
   return job;
  } catch {job.Dispose(); throw;} finally {if(p!=null)p.Dispose();}
 }
 public bool Running() {
  string exe=Path.Combine(Root,@"bin\winws2.exe");
  return Process.GetProcessesByName("winws2").Any(p=>{using(p){try{return String.Equals(p.MainModule.FileName,exe,StringComparison.OrdinalIgnoreCase);}catch{return false;}}});
 }
 public async Task<bool> WaitReady(CancellationToken token) {
  for(int n=0;n<40;n++) {await Task.Delay(100,token);if(Running()){await Task.Delay(150,token);return Running();}}
  return false;
 }
}
sealed class PanelApp : Form {
 Color background=Color.FromArgb(17,21,32), surface=Color.FromArgb(27,34,49), muted=Color.FromArgb(163,176,197), mint=Color.FromArgb(99,230,190);
 readonly DataGridView grid=new DataGridView();
 readonly Label status=new Label(), ver=new Label();
 readonly Button quick=new Button(), check=new Button(), start=new Button(), stop=new Button(), download=new Button(), admin=new Button();
 readonly CheckBox automatic=new CheckBox();
 readonly System.Windows.Forms.Timer updates=new System.Windows.Forms.Timer(), heartbeat=new System.Windows.Forms.Timer();
 Engine engine, pending; Job live; CancellationTokenSource cancel; bool working, updating, closing;
 string lastReportTag;
 static string LastProfile {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"last-profile");}}
 static string Preference {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"auto-off");}}
 static bool IsAdmin() {using(var id=WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);}
 static void SetupButton(Button b,string text,Color color,Color foreground) {
  b.Text=text;b.AutoSize=true;b.MinimumSize=new Size(76,32);b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;
  b.BackColor=color;b.ForeColor=foreground;b.Margin=new Padding(0,0,9,6);
 }
 Label Line(string name,float size,Color color) {return new Label{Text=name,AutoSize=true,Font=new Font("Segoe UI",size),ForeColor=color,Margin=new Padding(0,4,0,6)};}
 public PanelApp() {
  Text="Zapret Panel 0.2.0"; StartPosition=FormStartPosition.CenterScreen; ClientSize=new Size(780,480); MinimumSize=new Size(620,395);
  AutoScaleDimensions=new SizeF(96,96); AutoScaleMode=AutoScaleMode.Dpi; Font=new Font("Segoe UI",10); BackColor=background; ForeColor=Color.WhiteSmoke;
  var page=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(15,9,15,9),ColumnCount=1,RowCount=8};
  page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
  for(int i=0;i<8;i++)page.RowStyles.Add(new RowStyle(i==4?SizeType.Percent:SizeType.AutoSize,i==4?100:0));
  Controls.Add(page);
  page.Controls.Add(Line("ZAPRET PANEL",19,mint),0,0);
  page.Controls.Add(Line("Flowseal   ·   Проверка профилей в текущей сети",10,muted),0,1);
  ver.AutoSize=true;ver.Margin=new Padding(0,8,0,9);ver.ForeColor=muted;page.Controls.Add(ver,0,2);
  var tools=new FlowLayoutPanel{AutoSize=true,WrapContents=true,Dock=DockStyle.Fill,Margin=new Padding(0,2,0,5)};
  SetupButton(quick,"Найти ALT",mint,background);SetupButton(check,"Проверить все",surface,Color.WhiteSmoke);SetupButton(start,"Запустить",surface,Color.WhiteSmoke);
  SetupButton(stop,"Остановить",surface,Color.WhiteSmoke);SetupButton(download,"Обновить",surface,Color.WhiteSmoke);
  SetupButton(admin,"От администратора",surface,Color.WhiteSmoke);
  tools.Controls.AddRange(new Control[]{quick,check,start,stop,download,admin});page.Controls.Add(tools,0,3);
  grid.Dock=DockStyle.Fill;grid.BackgroundColor=surface;grid.RowHeadersVisible=false;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
  grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;grid.MultiSelect=false;
  grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.EnableHeadersVisualStyles=false;grid.RowTemplate.Height=25;
  grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;grid.ColumnHeadersHeight=34;
  grid.BorderStyle=BorderStyle.None;grid.GridColor=background;grid.DefaultCellStyle.BackColor=surface;grid.DefaultCellStyle.ForeColor=ForeColor;
  grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(53,72,98);grid.DefaultCellStyle.SelectionForeColor=Color.White;
  grid.ColumnHeadersDefaultCellStyle.BackColor=background;grid.ColumnHeadersDefaultCellStyle.ForeColor=muted;
  foreach(string c in new[]{"Профиль","Discord","YouTube","Итог"})grid.Columns.Add(c,c);
  grid.Columns[0].FillWeight=190;grid.Columns[3].FillWeight=120;page.Controls.Add(grid,0,4);
  automatic.AutoSize=true;automatic.Text="Автоматически загружать стабильные обновления Flowseal";automatic.Checked=!File.Exists(Preference);
  automatic.Margin=new Padding(0,9,0,4);page.Controls.Add(automatic,0,5);
  status.AutoSize=true;status.ForeColor=mint;status.MaximumSize=new Size(810,0);status.Margin=new Padding(0,3,0,4);page.Controls.Add(status,0,6);
  page.Controls.Add(Line("Проверяется HTTPS, не голос Discord и не воспроизведение YouTube. Службы и автозапуск не меняются.",9,muted),0,7);
  quick.Click+=async(s,e)=>await Scan(true);check.Click+=async(s,e)=>await Scan(false);start.Click+=async(s,e)=>await StartSelected();
  stop.Click+=(s,e)=>{if(cancel!=null){cancel.Cancel();status.Text="Останавливаю проверку…";}else{StopLive();status.Text="Профиль остановлен.";} RefreshButtons();};
  download.Click+=async(s,e)=>await Download(true);
  admin.Click+=(s,e)=>{try {Process.Start(new ProcessStartInfo(Application.ExecutablePath){UseShellExecute=true,Verb="runas"});Close();}catch(System.ComponentModel.Win32Exception){status.Text="Права администратора не выданы."; }};
  automatic.CheckedChanged+=async(s,e)=>{try{Directory.CreateDirectory(Path.GetDirectoryName(Preference));if(automatic.Checked){if(File.Exists(Preference))File.Delete(Preference);await Download(false);}else File.WriteAllText(Preference,"off");}catch(Exception ex){status.Text=ex.Message;}};
  grid.SelectionChanged+=(s,e)=>RefreshButtons();
  engine=Engine.ReadCache();Populate();
  status.Text=engine==null?"Загрузи официальный релиз Flowseal.": "Выбери профиль или запусти проверку.";
  Shown+=async(s,e)=>{if(automatic.Checked) await Download(false);};
  updates.Interval=6*60*60*1000;updates.Tick+=async(s,e)=>{if(automatic.Checked)await Download(false);};updates.Start();
  heartbeat.Interval=1200;heartbeat.Tick+=(s,e)=>{if(live!=null&&!working&&engine!=null&&!engine.Running()){StopLive();status.Text="Процесс профиля завершился.";RefreshButtons();}};heartbeat.Start();
  FormClosing+=(s,e)=>{if(working){e.Cancel=true;if(cancel!=null)cancel.Cancel();status.Text="Останавливаю текущую операцию. Затем закрой окно.";return;}closing=true;StopLive();};
  RefreshButtons();
 }
 void RefreshButtons() {
  bool enabled=engine!=null&&IsAdmin()&&!working;
  quick.Enabled=check.Enabled=enabled&&live==null;start.Enabled=enabled&&live==null&&grid.CurrentRow!=null;
  stop.Enabled=live!=null||cancel!=null;download.Enabled=!updating;admin.Visible=!IsAdmin();admin.Enabled=!working&&live==null;
  ver.Text=engine==null?"Движок не загружен":("Flowseal  "+engine.Tag+(pending==null?"":"   ·   Готово обновление "+pending.Tag));
 }
 void Populate() {
  grid.Rows.Clear(); lastReportTag=null;
  if(engine!=null)foreach(string x in engine.Profiles())grid.Rows.Add(x,"—","—","Не проверен");
  RefreshButtons();
 }
 void Adopt() {if(pending!=null&&!working&&live==null){engine=pending;pending=null;Populate();}}
 void StopLive() {if(live!=null){live.Dispose();live=null;}Adopt();}
 async Task Download(bool manual) {
  if(updating||closing)return;
  updating=true;RefreshButtons();
  if(manual||engine==null)status.Text="Проверяю стабильный релиз на GitHub…";
  try {
   var disk=await Task.Run(()=>Engine.Fetch());
   if(closing||IsDisposed)return;
   if(engine==null||disk.Tag!=engine.Tag){pending=disk;Adopt();status.Text=pending==null?"Официальный релиз готов.":"Обновление загружено. Сменится после остановки профиля.";}
   else if(manual)status.Text="Уже установлена актуальная поддерживаемая версия.";
  }catch(Exception e){if(!closing&&(manual||engine==null))status.Text="Не удалось обновить: "+e.Message;}
  finally{updating=false;if(!closing&&!IsDisposed)RefreshButtons();}
 }
 async Task StartSelected() {
  if(grid.CurrentRow==null||engine==null||working||live!=null)return;
  string profile=(string)grid.CurrentRow.Cells[0].Value;
  working=true;RefreshButtons();
  try{live=engine.Start(profile);if(!await engine.WaitReady(CancellationToken.None))throw new InvalidOperationException("Процесс Flowseal не запустился или сразу завершился.");
   status.Text="Запущен: "+profile;
  }catch(Exception e){StopLive();status.Text=e.Message;}
  finally{working=false;Adopt();RefreshButtons();}
 }
 static string Probe(string url,CancellationToken cancel,int timeout) {
  if(cancel.IsCancellationRequested)return "Отменено";
  try {
   var req=(HttpWebRequest)WebRequest.Create(url);req.Timeout=timeout;req.ReadWriteTimeout=timeout;
   req.Proxy=null;req.KeepAlive=false;req.AllowAutoRedirect=false;req.UserAgent="ZapretPanel/0.1";
   using(cancel.Register(()=>req.Abort()))using(var r=(HttpWebResponse)req.GetResponse()) return (int)r.StatusCode==200?"ОК":"HTTP "+(int)r.StatusCode;
  }catch(WebException e){using(var r=e.Response as HttpWebResponse){if(r!=null)return "HTTP "+(int)r.StatusCode;}return cancel.IsCancellationRequested?"Отменено":e.Status==WebExceptionStatus.Timeout?"Тайм-аут":"Нет связи";}
 }
 static async Task<string[]> Pair(CancellationToken t,int timeout) {
  return await Task.WhenAll(Task.Run(()=>Probe("https://discord.com/api/v10/gateway",t,timeout)),Task.Run(()=>Probe("https://www.youtube.com/generate_204",t,timeout)));
 }
 static bool YouOk(string s) {return s=="HTTP 204";}
 static string Preferred() {try{return File.Exists(LastProfile)?File.ReadAllText(LastProfile).Trim():"";}catch{return "";}}
 static void Remember(string profile) {try{Directory.CreateDirectory(Path.GetDirectoryName(LastProfile));File.WriteAllText(LastProfile,profile);}catch(IOException){}catch(UnauthorizedAccessException){}}
 static string SpeedLabel(int tested,int total,bool quick) {return (quick?"Быстрый поиск":"Полная проверка")+"  "+tested+"/"+total;}
 async Task Scan(bool fast) {
  if(engine==null||live!=null||working)return;
  if(Engine.ExternalRunning()){status.Text="Уже есть активная копия Zapret. Останови её вручную перед тестом.";return;}
  working=true;cancel=new CancellationTokenSource();var t=cancel.Token;RefreshButtons();
  int best=-1;var winners=new List<DataGridViewRow>();
  try {
   foreach(DataGridViewRow row in grid.Rows)for(int c=1;c<=3;c++){row.Cells[c].Value=c==3?"Не проверен":"—";row.Cells[c].Style.ForeColor=Color.Empty;}
   status.Text="Проверяю связь без профиля…";
   var baseline=await Pair(t,fast?2000:4500); t.ThrowIfCancellationRequested();
   int tested=0;
   var previous=Preferred();
   foreach(DataGridViewRow row in grid.Rows.Cast<DataGridViewRow>().OrderBy(x=>fast&&String.Equals((string)x.Cells[0].Value,previous,StringComparison.OrdinalIgnoreCase)?0:1)) {
    tested++;
    t.ThrowIfCancellationRequested();string profile=(string)row.Cells[0].Value;
    status.Text=SpeedLabel(tested,grid.Rows.Count,fast)+": "+profile;
    try {
     using(var j=engine.Start(profile)) {
      if(!await engine.WaitReady(t)) {row.Cells[3].Value="Не запустился";continue;}
      var res=await Pair(t,fast?2000:4500); t.ThrowIfCancellationRequested();
      bool d=res[0]=="ОК", y=YouOk(res[1]);
      if(d&&y){var repeat=await Pair(t,fast?2600:4500);t.ThrowIfCancellationRequested();d=repeat[0]=="ОК";y=YouOk(repeat[1]);res=repeat;}
      row.Cells[1].Value=res[0];row.Cells[2].Value=y?"ОК":res[1];row.Cells[3].Value=d&&y?"2 из 2":d||y?"1 из 2":"0 из 2";
      if(d)row.Cells[1].Style.ForeColor=mint;if(y)row.Cells[2].Style.ForeColor=mint;
      int score=(d?1:0)+(y?1:0);
      if(score>best){best=score;winners.Clear();} if(score==best)winners.Add(row);
      if(fast&&score==2){Remember(profile);break;}
     }
    }catch(InvalidOperationException){throw;}
    for(int i=0;i<15&&engine.Running();i++)await Task.Delay(80,t);
    if(engine.Running())throw new InvalidOperationException("Предыдущий профиль не завершился. Следующий не запущен.");
   }
   if(best>0) {
    foreach(var row in winners){row.Cells[3].Style.ForeColor=mint;if(best==2)row.Cells[3].Value="Оба доступны";}
    grid.CurrentCell=winners[0].Cells[0];
    if(best==2)Remember((string)winners[0].Cells[0].Value);
   }
   lastReportTag=engine.Tag;
   status.Text=(baseline[0]=="ОК"&&YouOk(baseline[1]))?"Оба адреса отвечали и без Zapret. Тест не доказал, что профиль нужен.":fast&&best==2?("Подходящий профиль найден. Проверено "+tested+" из "+grid.Rows.Count+". Он не оставлен включённым."):best>0?"Готово. Лучшие ответы подсвечены. Ни один профиль не оставлен включённым.":fast?"Быстрый поиск не нашёл профиль. Попробуй полную проверку с более длинным тайм-аутом.":"Ни один профиль не прошёл проверку HTTPS.";
  } catch(OperationCanceledException){status.Text="Проверка остановлена. Профиль не оставлен включённым.";}
  catch(Exception e){status.Text="Проверка остановлена: "+e.Message;}
  finally{cancel.Dispose();cancel=null;working=false;Adopt();RefreshButtons();}
 }
 public static void SelfTest() {
  using(var f=new PanelApp()) {
   using(var g=f.CreateGraphics()) { if(g.DpiX<96)throw new Exception("DPI"); Console.WriteLine("DPI="+g.DpiX); }
   if(f.grid.Columns.Count!=4||f.check.Text!="Проверить все"||f.quick.Text!="Найти ALT"||f.start.Text!="Запустить")throw new Exception("UI");
   if(!YouOk("HTTP 204")||YouOk("HTTP 403"))throw new Exception("HTTPS classification");
   using(var j=new Job()){}
   var launch="start \"zapret: %~n0\" /min \"%BIN%winws2.exe\" --dummy ^\r\n--arg";
   if(Engine.QuietProfile(launch)!="start \"\" /b \"%BIN%winws2.exe\" --dummy ^\r\n--arg")throw new Exception("Quiet profile");
   var dto=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>("{\"assets\":[{\"name\":\"other.zip\"},{\"name\":\"zapret-discord-youtube-2.0.0.zip\",\"size\":123}]}");
   if(Convert.ToInt32(Engine.FindAsset(dto,"zapret-discord-youtube-2.0.0.zip")["size"])!=123)throw new Exception("Release JSON");
   var root=Path.Combine(Path.GetTempPath(),"ZapretPanel-test-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(root);
   try {
    File.WriteAllText(Path.Combine(root,"general (ALT3).bat"),"@echo off\r\necho OK>fixture-ok.txt\r\n");
    File.WriteAllText(Path.Combine(root,"service.bat"),"@echo off\r\nexit /b\r\n");
    var e=new Engine{Root=root,Tag="2.0.0"};
    if(e.Profiles().Length!=1)throw new Exception("Profile filter");
    string marker=Path.Combine(root,"fixture-ok.txt");
    if(!Engine.ExternalRunning()){
     using(var j=e.Start("general (ALT3).bat")){
      for(int i=0;i<30&&!File.Exists(marker);i++)Thread.Sleep(100);
      if(!File.Exists(marker))throw new Exception("Profile process was not launched.");
     }
    }
   } finally {Directory.Delete(root,true);}
  }
 }
}
