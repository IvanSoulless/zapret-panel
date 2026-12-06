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
  if(args.Contains("--ui-preview")) { PanelApp.RenderPreview(Path.GetDirectoryName(Application.ExecutablePath)); return; }
  if(args.Contains("--self-test")) { PanelUpdate.SelfTest(); PanelApp.SelfTest(); return; }
  if(args.Contains("--verify-release-check")){
   try{
    var release=PanelUpdate.Check();
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),"release-check.txt"),release==null?"Up to date":release.Version.ToString(3));
   }catch(Exception e){Console.Error.WriteLine(e.Message);Environment.ExitCode=1;}
   return;
  }
  if(args.Contains("--verify-update-zip")){
   var folder=Path.GetDirectoryName(Application.ExecutablePath);
   var verified=Path.Combine(folder,"fixture-verified");
   var test=new PanelUpdate.Release{Version=new Version(1,0,0,0),Size=21605409,Hash="f4ee3cace0bcc47cb3efd92dedb9efa07dd4e11ca9d0cc64e720ccedaa10e240"};
   try{
    PanelUpdate.VerifyZip(args[1],test);
    PanelUpdate.Unpack(args[1],verified,test.Version);
    test.Hash=new string('0',64);
    try{PanelUpdate.VerifyZip(args[1],test);throw new Exception("Accepted incorrect SHA-256");}catch(InvalidDataException){}
    var invalid=Path.Combine(folder,"fixture-invalid.zip");
    using(var f=new FileStream(invalid,FileMode.CreateNew))using(var a=new ZipArchive(f,ZipArchiveMode.Create))
      using(var part=a.CreateEntry("../unexpected.txt").Open())part.WriteByte(1);
    try{PanelUpdate.Unpack(invalid,Path.Combine(folder,"invalid-target"),test.Version);throw new Exception("Accepted invalid archive entry");}catch(InvalidDataException){}
    File.WriteAllText(Path.Combine(folder,"update-test.txt"),"Archive SHA-256, staged extraction, executable version and rejection checks passed.");
   }catch(Exception e){File.WriteAllText(Path.Combine(folder,"update-test.txt"),e.ToString());Environment.ExitCode=1;}
   return;
  }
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
  if(args.Contains("--verify-telegram")) {
   string folder=Path.GetDirectoryName(Application.ExecutablePath);
   Engine.Cache=Path.Combine(folder,"verify-flowseal");
   try{var path=TelegramApp.GetVerified();File.WriteAllText(Path.Combine(folder,"verify-telegram.txt"),Path.GetFileName(path)+" | "+new FileInfo(path).Length);}
   catch(Exception e){File.WriteAllText(Path.Combine(folder,"verify-telegram.txt"),e.ToString());Environment.ExitCode=1;}
   return;
  }

  string bridge=null;
  var arg=args.FirstOrDefault(x=>x.StartsWith("--update-bridge=",StringComparison.Ordinal));
  if(arg!=null){
   string id=arg.Substring("--update-bridge=".Length);
   if(Regex.IsMatch(id,@"\A[a-f0-9]{32}\z"))bridge=StartupBridge.Prefix+id;
  }
  bool oneClickUpdate=args.Contains("--check-update");
  if(oneClickUpdate&&StartupBridge.IsAdmin()){
   MessageBox.Show("Windows не запустила модуль обновления без повышенных прав. Открой панель обычным двойным щелчком.","Обновление приложения");
   return;
  }
  if(oneClickUpdate){
   const string prefix="--update-ack=";
   var ack=args.FirstOrDefault(x=>x.StartsWith(prefix,StringComparison.Ordinal));
   if(ack!=null&&Regex.IsMatch(ack.Substring(prefix.Length),@"\A[a-f0-9]{32}\z")){
    try{using(var signal=EventWaitHandle.OpenExisting(StartupBridge.AckPrefix+ack.Substring(prefix.Length)))signal.Set();}
    catch(WaitHandleCannotBeOpenedException){return;}
    catch(UnauthorizedAccessException){return;}
   }
  }
  if(!args.Contains("--no-admin")&&arg==null&&!StartupBridge.IsAdmin()&&StartupBridge.TryElevated())return;
  Application.Run(new PanelApp(updateBridge:bridge,updateOnShow:oneClickUpdate));
 }
}
static class StartupBridge {
 internal const string Prefix=@"Local\ZapretPanel-Update-";
 internal const string AckPrefix=@"Local\ZapretPanel-Update-Ack-";
 internal static bool IsAdmin() {
  using(var identity=WindowsIdentity.GetCurrent())
   return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
 }
 internal static async Task OpenUpdateFromDesktop(){
  var nonce=Guid.NewGuid().ToString("N");
  using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,AckPrefix+nonce)){
   OpenFromDesktop(Application.ExecutablePath,"--no-admin --check-update --update-ack="+nonce);
   if(!await Task.Run(()=>signal.WaitOne(6500)))
    throw new InvalidOperationException("Windows не подтвердила запуск обновления без прав администратора. Закрой панель и открой её обычным двойным щелчком.");
  }
 }
 internal static void OpenFromDesktop(string file,string args){
  // Ask the user's desktop shell to open the updater without using this process's admin token.
  // The receiving process still independently rejects elevated checks and installs.
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
  dynamic windows=shell.Windows();
  object location=0, root=0;
  int desktopHandle=0;
  dynamic desktop=windows.FindWindowSW(ref location,ref root,8,out desktopHandle,1);
  if(desktop==null||desktopHandle==0)throw new InvalidOperationException("Не найден рабочий стол Windows.");
  dynamic desktopShell=desktop.Document.Application;
  desktopShell.ShellExecute(file,args,Path.GetDirectoryName(file),"open",1);
 }
 internal static bool TryElevated(){
  var nonce=Guid.NewGuid().ToString("N");
  using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,Prefix+nonce)){
   Process child;
   try{child=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--update-bridge="+nonce){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(Application.ExecutablePath)});}
   catch(System.ComponentModel.Win32Exception){return false;}
   if(child==null)return false;
   using(child)child.WaitForExit();
   if(signal.WaitOne(0)){
    try{Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--no-admin --check-update"){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Application.ExecutablePath)});}
    catch(System.ComponentModel.Win32Exception e){MessageBox.Show(e.Message,"Не удалось открыть обновление");}
   }
   return true;
  }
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
 internal static WebClient Client() {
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


static class TelegramApp {
 internal const string Repo="https://github.com/Flowseal/tg-ws-proxy";
 internal static string AssetName(string architecture) {
  return architecture=="ARM64"?"TgWsProxy_windows_arm64.exe":(architecture=="AMD64"?"TgWsProxy_windows.exe":null);
 }

 internal const string Version="v1.12.0";
 const string Hash="sha256:859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a";
 const long Size=21843941;
 internal const int Port=1443;
 internal static string GetVerified() {
  var name=AssetName(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432")??Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"));
  if(name!="TgWsProxy_windows.exe")throw new InvalidOperationException("В эту тестовую сборку включён компонент Windows x64.");
  var bundled=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Telegram",name);
  if(!Verify(bundled,Hash,Size))throw new InvalidDataException("Проверь, что весь архив распакован: комплектный файл отсутствует или повреждён.");
  var dir=Path.Combine(Path.GetDirectoryName(Engine.Cache),"TelegramPanel",Version);
  Directory.CreateDirectory(dir);
  var dest=Path.Combine(dir,name);
  if(!File.Exists(dest)){
   var stage=Path.Combine(dir,Guid.NewGuid().ToString("N")+".stage");
   try{
    File.Copy(bundled,stage);if(!Verify(stage,Hash,Size))throw new InvalidDataException("Не совпала контрольная сумма.");
    File.Move(stage,dest);
   }finally{if(File.Exists(stage))File.Delete(stage);}
  }
  if(!Verify(dest,Hash,Size))throw new InvalidDataException("Локальная копия не прошла проверку.");
  return dest;
 }
 internal static string Setup(string exe) {
  var dir=Path.Combine(Path.GetDirectoryName(exe),"TgWsProxy_data");
  Directory.CreateDirectory(dir);
  var path=Path.Combine(dir,"config.json");
  var json=new JavaScriptSerializer();
  if(!File.Exists(path)){
   var bytes=new byte[16];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
   string key=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
   var cfg=new Dictionary<string,object>{{"host","127.0.0.1"},{"port",Port},{"secret",key},{"check_updates",false}};
   using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
    using(var writer=new StreamWriter(f,new UTF8Encoding(false)))writer.Write(json.Serialize(cfg));
  }
  var values=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
  var secret=Convert.ToString(values["secret"]);
  if(Convert.ToString(values["host"])!="127.0.0.1"||Convert.ToInt32(values["port"])!=Port||
   !Regex.IsMatch(secret,@"\A[0-9a-fA-F]{32}\z"))throw new InvalidDataException("Внешние настройки прокси не совпадают с настройками панели.");
  var marker=Path.Combine(dir,".first_run_done_mtproto");
  if(!File.Exists(marker))using(File.Create(marker)){}
  return "tg://proxy?server=127.0.0.1&port="+Port+"&secret=dd"+secret;
 }
 internal static bool PortListening() {
  return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
    .Any(e=>e.Port==Port&&(e.Address.Equals(IPAddress.Loopback)||e.Address.Equals(IPAddress.Any)||e.Address.Equals(IPAddress.IPv6Any)));
 }
 internal static bool ExistingProxy() {
  return Process.GetProcesses().Any(p=>{using(p){return p.ProcessName.StartsWith("TgWsProxy",StringComparison.OrdinalIgnoreCase);}});
 }
 static bool Verify(string f,string hash,long size) {
  if(!File.Exists(f)||new FileInfo(f).Length!=size)return false;
  using(var stream=File.OpenRead(f))using(var sha=SHA256.Create())
   return String.Equals("sha256:"+BitConverter.ToString(sha.ComputeHash(stream)).Replace("-",""),hash,StringComparison.OrdinalIgnoreCase);
 }
}
sealed class FailureGate {
 bool good; int failed;
 internal bool SeenHealthy {get{return good;}}
 internal bool Sample(int mask) {
  if(mask==0){good=true;failed=0;return false;}
  if(!good)return false;
  bool again=(failed&mask)!=0;failed=mask;return again;
 }
 internal void Reset(){good=false;failed=0;}
}
sealed class PowerButton : Button {
 public Color FillColor=Color.Teal, RingColor=Color.Silver, GlyphColor=Color.White;
 public PowerButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);Cursor=Cursors.Hand;}
 protected override void OnPaint(PaintEventArgs e) {
  e.Graphics.Clear(Parent.BackColor);e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
  float n=Math.Min(Width,Height)-5,x=(Width-n)/2,y=(Height-n)/2,w=n*.30f,cx=Width/2f,cy=Height/2f;
  using(var b=new SolidBrush(RingColor)) e.Graphics.FillEllipse(b,x,y,n,n);
  float inset=n*.08f;using(var b=new SolidBrush(FillColor))e.Graphics.FillEllipse(b,x+inset,y+inset,n-2*inset,n-2*inset);
  using(var p=new Pen(GlyphColor,Math.Max(2,n*.039f))){
   p.StartCap=System.Drawing.Drawing2D.LineCap.Round;p.EndCap=p.StartCap;
   e.Graphics.DrawArc(p,cx-w/2,cy-w/2,w,w,303,294);
   e.Graphics.DrawLine(p,cx,cy-w*.70f,cx,cy-w*.05f);
  }
  if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,new Rectangle(1,1,Width-2,Height-2),GlyphColor,Parent.BackColor);
 }
}


static class PanelUpdate {
 internal const string Repo="https://github.com/IvanSoulless/zapret-panel";
 const long Limit=96*1024*1024;
 internal static string VersionText {get{return Current.ToString(3);}}
 static string PreviousFile {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"previous-app.txt");}}
 static string DesktopLink {get{
  var desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
  if(String.IsNullOrEmpty(desktop))throw new IOException("Windows не сообщила путь к рабочему столу.");
  return Path.Combine(desktop,"Zapret Panel — запуск.lnk");
 }}
 internal static bool ValidApp(string path) {
  try{return Path.IsPathRooted(path)&&Path.GetFileName(path).Equals("ZapretPanel.exe",StringComparison.OrdinalIgnoreCase)&&
    FileVersionInfo.GetVersionInfo(path).ProductName=="Zapret Panel";
  }catch{return false;}
 }
 static string Digest(string path){
  using(var a=SHA256.Create())using(var f=File.OpenRead(path))return Convert.ToBase64String(a.ComputeHash(f));
 }
 internal static string Previous(){
  try{
   var lines=File.ReadAllLines(PreviousFile);
   if(lines.Length!=2||String.Equals(lines[0],Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)||!ValidApp(lines[0]))return null;
   return lines[0];
  }catch{return null;}
 }
 internal static void SavePrevious(string path){
  Directory.CreateDirectory(Path.GetDirectoryName(PreviousFile));
  var temp=PreviousFile+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{
   File.WriteAllLines(temp,new[]{path,Digest(path)});
   if(File.Exists(PreviousFile))File.Replace(temp,PreviousFile,null);else File.Move(temp,PreviousFile);
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
 internal static void VerifyPrevious(string path){
  var lines=File.ReadAllLines(PreviousFile);
  if(lines.Length!=2||lines[0]!=path||!ValidApp(path)||lines[1]!=Digest(path))throw new InvalidDataException("Предыдущий файл удалён или изменился. Автоматический откат остановлен.");
 }
 internal static void WriteShortcut(string exe){WriteShortcut(exe,DesktopLink);}
 static void WriteShortcut(string exe,string link){
  if(!ValidApp(exe))throw new InvalidDataException("Не найден исполняемый файл Zapret Panel.");
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  if(File.Exists(link)){
   dynamic before=shell.CreateShortcut(link);
   string target=before.TargetPath;
   if(!ValidApp(target)&&!Path.GetFileName(target).Equals("ZapretPanel.exe",StringComparison.OrdinalIgnoreCase))
    throw new IOException("На рабочем столе уже есть другой ярлык с таким именем.");
  }
  string temp=Path.Combine(Path.GetDirectoryName(link),"ZapretPanel-"+Guid.NewGuid().ToString("N")+".lnk");
  try{
   dynamic shortcut=shell.CreateShortcut(temp);
   shortcut.TargetPath=exe;shortcut.WorkingDirectory=Path.GetDirectoryName(exe);
   shortcut.IconLocation=exe+",0";shortcut.Description="Запустить выбранную версию Zapret Panel";
   shortcut.Save();
   dynamic check=shell.CreateShortcut(temp);
   if(!String.Equals((string)check.TargetPath,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("Windows сохранила неверный путь ярлыка.");
   if(File.Exists(link))File.Replace(temp,link,null);else File.Move(temp,link);
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
 internal static void SwitchVersion(string next){
  string current=Application.ExecutablePath;
  SavePrevious(current);WriteShortcut(next);
  try{
   if(StartupBridge.IsAdmin())StartupBridge.OpenFromDesktop(next,"");
   else if(Process.Start(new ProcessStartInfo(next){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(next)})==null)
    throw new IOException("Windows не запустила выбранную версию.");
  }catch{
   try{WriteShortcut(current);}catch(Exception){}
   throw;
  }
 }
 internal static string Explain(Exception e){
  var w=e as WebException;
  if(w!=null){
   var http=w.Response as HttpWebResponse;
   if(http!=null){
    int code=(int)http.StatusCode;http.Dispose();
    if(code==403||code==429)return "GitHub временно ограничил запросы. Попробуй позже.";
    if(code==404)return "GitHub не нашёл опубликованный стабильный релиз.";
    return "GitHub ответил HTTP "+code+". Попробуй ещё раз позже.";
   }
   if(w.Status==WebExceptionStatus.Timeout)return "GitHub не ответил вовремя. Проверь интернет и повтори.";
   return "Нет связи с GitHub. Проверь интернет и повтори.";
  }
  if(e is InvalidDataException||e is InvalidOperationException)return e.Message;
  if(e is UnauthorizedAccessException)return "Windows не дала записать файлы обновления или ярлык.";
  if(e is System.Runtime.InteropServices.COMException)return "Не удалось обратиться к рабочему столу Windows. Открой панель обычным запуском.";
  if(e is IOException)return "Не удалось сохранить обновление или ярлык. Проверь свободное место и доступ к папке.";
  return "Не удалось завершить действие. Текущая версия не удалена.";
 }
 internal sealed class Release {public Version Version;public string Url,Hash;public long Size;}
 internal static Version Current {get{return typeof(PanelUpdate).Assembly.GetName().Version;}}
 internal static Release Parse(Dictionary<string,object> dto,Version current){
  if((bool)dto["draft"]||(bool)dto["prerelease"])throw new InvalidDataException("Стабильный релиз не найден.");
  string tag=(string)dto["tag_name"];
  if(!Regex.IsMatch(tag,@"\Av\d{1,4}\.\d{1,4}\.\d{1,4}\z"))throw new InvalidDataException("Неизвестный тег релиза.");
  var v=new Version(tag.Substring(1)+".0");
  if(v<=current)return null;
  string name="ZapretPanel-"+v.ToString(3)+"-windows-x64.zip";
  var asset=Engine.FindAsset(dto,name);
  string url=Repo+"/releases/download/"+tag+"/"+name;
  long size=Convert.ToInt64(asset["size"]);
  string digest=asset["digest"] as string;
  if((string)asset["browser_download_url"]!=url||digest==null||!Regex.IsMatch(digest,@"\Asha256:[a-f0-9]{64}\z",RegexOptions.IgnoreCase)||size<1||size>Limit)
   throw new InvalidDataException("Не удалось подтвердить адрес или SHA-256 архива.");
  return new Release{Version=v,Url=url,Hash=digest.Substring(7),Size=size};
 }
 internal static Release Check() {
  using(var w=Engine.Client()){
   string json=w.DownloadString("https://api.github.com/repos/IvanSoulless/zapret-panel/releases/latest");
   return Parse(new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json),Current);
  }
 }
 static readonly string[] Expected={"ZapretPanel.exe","Инструкция.txt","Telegram/LICENSE.txt","Telegram/TgWsProxy_windows.exe"};
 static void CopyBounded(Stream source,Stream target,long max,Action<int> onPercent=null) {
  byte[] buf=new byte[65536];long total=0;int last=-1,n;
  while((n=source.Read(buf,0,buf.Length))!=0){
   total+=n;if(total>max)throw new InvalidDataException("Файл больше ожидаемого.");
   target.Write(buf,0,n);
   if(onPercent!=null){int progress=(int)(100*total/max);if(progress!=last){last=progress;onPercent(progress);}}
  }
  if(total!=max)throw new InvalidDataException("Файл загружен не полностью.");
 }
 internal static void VerifyZip(string file,Release release){
  if(new FileInfo(file).Length!=release.Size)throw new InvalidDataException("Размер архива не совпал.");
  using(var hash=SHA256.Create())using(var stream=File.OpenRead(file)){
   string actual=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","");
   if(!String.Equals(actual,release.Hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("SHA-256 архива не совпала.");
  }
 }
 internal static void Unpack(string file,string target,Version version) {
  using(var stream=File.OpenRead(file))using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
   var map=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);long bytes=0;
   foreach(var entry in zip.Entries){
    string name=entry.FullName.Replace('\\','/');
    if(!Expected.Contains(name)||map.ContainsKey(name)||entry.Length<1||entry.Length>Limit-bytes)
     throw new InvalidDataException("Неожиданный файл в архиве обновления.");
    bytes+=entry.Length;map.Add(name,entry);
   }
   if(map.Count!=Expected.Length)throw new InvalidDataException("Контрольный набор обновления неполный.");
   Directory.CreateDirectory(Path.Combine(target,"Telegram"));
   foreach(var pair in map){
    using(var input=pair.Value.Open())
    using(var output=new FileStream(Path.Combine(target,pair.Key.Replace('/',Path.DirectorySeparatorChar)),FileMode.CreateNew,FileAccess.Write,FileShare.None))
      CopyBounded(input,output,pair.Value.Length);
   }
  }
  var info=FileVersionInfo.GetVersionInfo(Path.Combine(target,"ZapretPanel.exe"));
  if(info.ProductName!="Zapret Panel"||info.FileMajorPart!=version.Major||info.FileMinorPart!=version.Minor||
     info.FileBuildPart!=version.Build||info.FilePrivatePart!=0)throw new InvalidDataException("Версия файла не совпала с тегом.");
 }
 internal static string Install(Release release,Action<int> onPercent){
  var root=Path.Combine(Path.GetDirectoryName(Engine.Cache),"Versions");
  Directory.CreateDirectory(root);
  var temp=Path.Combine(root,"staging-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(temp);
  var zip=Path.Combine(temp,"archive.zip");
  try{
   string body=Path.Combine(temp,"package");
   using(var w=Engine.Client())using(var stream=w.OpenRead(release.Url))
    using(var f=new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None))CopyBounded(stream,f,release.Size,onPercent);
   VerifyZip(zip,release);Unpack(zip,body,release.Version);
   var dest=Path.Combine(root,release.Version.ToString(3)+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
   Directory.Move(body,dest);
   return Path.Combine(dest,"ZapretPanel.exe");
  }finally{
   foreach(string path in Expected.Select(name=>Path.Combine(temp,"package",name.Replace('/',Path.DirectorySeparatorChar))).Concat(new[]{zip}))
    try{if(File.Exists(path))File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
   foreach(string path in new[]{Path.Combine(temp,"package","Telegram"),Path.Combine(temp,"package"),temp})
    try{if(Directory.Exists(path))Directory.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
  }
 }
 internal static void SelfTest() {
  const string hash="0000000000000000000000000000000000000000000000000000000000000000";
  if(Explain(new WebException("fixture",WebExceptionStatus.Timeout)).IndexOf("вовремя",StringComparison.Ordinal)<0)
   throw new Exception("Update timeout diagnostics");
  var testRoot=Path.Combine(Path.GetTempPath(),"ZapretPanel-shortcut-test-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(testRoot);
  try{
   var current=Application.ExecutablePath;
   var other=Path.Combine(testRoot,"ZapretPanel.exe");File.Copy(current,other);
   var link=Path.Combine(testRoot,"test.lnk");
   WriteShortcut(current,link);
   WriteShortcut(other,link);
   dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
   if(!String.Equals((string)shell.CreateShortcut(link).TargetPath,other,StringComparison.OrdinalIgnoreCase))
    throw new Exception("Shortcut did not switch versions");
  }finally{Directory.Delete(testRoot,true);}
  var v=new Version(1,0,1,0); var name="ZapretPanel-1.0.2-windows-x64.zip";
  var asset=new Dictionary<string,object>{{"name",name},{"digest","sha256:"+hash},{"size",42},{"browser_download_url",Repo+"/releases/download/v1.0.2/"+name}};
  var dto=new Dictionary<string,object>{{"tag_name","v1.0.2"},{"draft",false},{"prerelease",false},{"assets",new[]{asset}}};
  if(Parse(dto,v).Version.ToString(3)!="1.0.2"||Parse(dto,new Version(1,0,2,0))!=null||Parse(dto,new Version(2,0,0,0))!=null)
   throw new Exception("Update version comparison");
  asset["browser_download_url"]="https://example.invalid/"+name;
  try{Parse(dto,v);throw new Exception("Accepted untrusted update URL");}catch(InvalidDataException){}
 }
}

sealed class QuietButton : Button {
 public Color DisabledText, DisabledBack, Edge;
 protected override void OnPaint(PaintEventArgs e) {
  if(Enabled||DisabledBack.IsEmpty){base.OnPaint(e);return;}
  e.Graphics.Clear(DisabledBack);
  using(var pen=new Pen(Edge))e.Graphics.DrawRectangle(pen,0,0,Math.Max(0,ClientSize.Width-1),Math.Max(0,ClientSize.Height-1));
  TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,DisabledText,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
 }
}
sealed class RoundedCard : TableLayoutPanel {
 protected override void OnSizeChanged(EventArgs e){
  base.OnSizeChanged(e);
  if(Width<24||Height<24)return;
  using(var path=new System.Drawing.Drawing2D.GraphicsPath()){
   int d=20;
   path.AddArc(0,0,d,d,180,90);path.AddArc(Width-d,0,d,d,270,90);
   path.AddArc(Width-d,Height-d,d,d,0,90);path.AddArc(0,Height-d,d,d,90,90);path.CloseFigure();
   Region=new Region(path);
  }
 }
}
sealed class PanelApp : Form {
 Color background=Color.FromArgb(17,21,32), surface=Color.FromArgb(27,34,49), muted=Color.FromArgb(163,176,197), mint=Color.FromArgb(99,230,190);
 readonly DataGridView grid=new DataGridView();
 readonly Label status=new Label(), ver=new Label();
 readonly Button appUpdate=new QuietButton(), appOptions=new QuietButton();
 readonly Label appVersion=new Label();
 DateTime lastNetworkCheck;
 string updateReport="Не проверялось", lastIssue="Нет";
 ToolStripMenuItem trayState, trayNetwork, trayProxy;
 bool appUpdating;
 readonly Button check=new QuietButton(), start=new QuietButton(), stop=new QuietButton(), download=new QuietButton(), admin=new QuietButton();
 readonly CheckBox automatic=new CheckBox();
 readonly System.Windows.Forms.Timer updates=new System.Windows.Forms.Timer(), heartbeat=new System.Windows.Forms.Timer();
 Engine engine, pending; Job live; CancellationTokenSource cancel; bool working, updating, closing;
 string lastReportTag;
 static string LastProfile {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"last-profile");}}
 static string Preference {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"auto-off");}}
 static bool IsAdmin(){return StartupBridge.IsAdmin();}
 static void SetupButton(Button b,string text,Color color,Color foreground) {
  b.Text=text;b.AutoSize=true;b.MinimumSize=new Size(76,32);b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;
  b.BackColor=color;b.ForeColor=foreground;b.Margin=new Padding(0,0,9,6);
 }
 Label Line(string name,float size,Color color) {return new Label{Text=name,AutoSize=true,Font=new Font("Segoe UI",size),ForeColor=color,Margin=new Padding(0,4,0,6)};}

 readonly Label headline=new Label(), subtitle=new Label(), themeCaption=new Label(), heroMode=new Label();
 readonly ComboBox theme=new ComboBox();
 readonly PowerButton primary=new PowerButton();
 readonly Button details=new QuietButton(), again=new QuietButton(), fastAll=new QuietButton(), refresh=new QuietButton(), telegram=new QuietButton();
 readonly CheckBox autoSwitch=new CheckBox();
 readonly System.Windows.Forms.Timer monitor=new System.Windows.Forms.Timer();
 readonly FailureGate gate=new FailureGate();
 bool recovering, abortRecovery, telegramBusy, proxyReady;
 Process proxyProcess; Job proxyJob; string proxyLink;
 readonly Label proxyTitle=new Label(), proxyNote=new Label();
 readonly Button connectTelegram=new QuietButton(), copyReport=new QuietButton();
 readonly TableLayoutPanel proxyCard=new RoundedCard();
 readonly System.Windows.Forms.Timer proxyWatch=new System.Windows.Forms.Timer();
 DateTime retryAfter;
 readonly Label actionHint=new Label(), discordChip=new Label(), youtubeChip=new Label();
 readonly ComboBox profiles=new ComboBox();
 readonly FlowLayoutPanel chips=new FlowLayoutPanel(), scanButtons=new FlowLayoutPanel();
 readonly ToolTip tip=new ToolTip();
 string[] liveReadings;
 DateTime refreshedAt;
 bool refreshing;
 sealed class Entry {public string File;public override string ToString(){return NameOf(File);}}
 readonly TableLayoutPanel page=new TableLayoutPanel(), drawer=new TableLayoutPanel(), header=new TableLayoutPanel(), hero=new RoundedCard();
 readonly FlowLayoutPanel mainActions=new FlowLayoutPanel(), tools=new FlowLayoutPanel();
 readonly ProgressBar progress=new ProgressBar();
 readonly Panel viewport=new Panel();
 readonly bool preview;
 readonly string updateBridge;
 NotifyIcon tray;
 ContextMenuStrip trayMenu;
 Icon ownIcon;
 bool exitRequested, trayNotified;
 void RestoreWindow(){
  if(!Visible)Show();
  WindowState=FormWindowState.Normal;Activate();
 }
 void CloseWindow(){exitRequested=true;Close();}
 void InitTray(){
  ownIcon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
  if(ownIcon!=null)Icon=ownIcon;
  trayMenu=new ContextMenuStrip();
  trayMenu.Items.Add("Открыть Zapret Panel",null,(s,e)=>RestoreWindow());
  trayMenu.Items.Add(new ToolStripSeparator());
  trayState=(ToolStripMenuItem)trayMenu.Items.Add("");
  trayNetwork=(ToolStripMenuItem)trayMenu.Items.Add("");
  trayProxy=(ToolStripMenuItem)trayMenu.Items.Add("");
  trayState.Enabled=trayNetwork.Enabled=trayProxy.Enabled=false;
  trayMenu.Items.Add(new ToolStripSeparator());
  trayMenu.Items.Add("Выход",null,async(s,e)=>{
   if(exitRequested||appUpdating){RestoreWindow();return;}
   exitRequested=true;
   if(working||recovering){RestoreWindow();StopAction();while((working||recovering)&&!IsDisposed)await Task.Delay(150);}
   if(!IsDisposed)Close();
  });
  tray=new NotifyIcon{Icon=Icon??SystemIcons.Application,Text="Zapret Panel",ContextMenuStrip=trayMenu,Visible=true};
  trayMenu.Opening+=(s,e)=>UpdateTray();
  tray.MouseDoubleClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindow();};
  FormClosed+=(s,e)=>{
   if(tray!=null){tray.Visible=false;tray.Dispose();}
   if(trayMenu!=null)trayMenu.Dispose();
   if(ownIcon!=null)ownIcon.Dispose();
  };
 }
 void UpdateTray(){
  if(tray==null)return;
  string profile=live==null?"Профиль выключен":"Активен "+NameOf(activeProfile);
  string network=lastNetworkCheck==default(DateTime)?"HTTPS: не проверялся":"Последний HTTPS: "+lastNetworkCheck.ToString("g");
  string proxy=telegramBusy?"Прокси запускается":proxyReady?"Локальный прокси запущен":"Прокси выключен";
  trayState.Text=cancel!=null?"Идёт проверка":profile;
  trayNetwork.Text=network;trayProxy.Text=proxy;
  string tipText=trayState.Text+"\n"+(lastNetworkCheck==default(DateTime)?"Не проверялся":lastNetworkCheck.ToString("HH:mm"))+" · "+(proxyReady?"Прокси вкл.":"Прокси выкл.");
  tray.Text=tipText.Length<=63?tipText:"Zapret Panel · "+(live==null?"Выключено":"Профиль активен");
 }
 bool expanded, dark;
 string recommendation, activeProfile;
 Color ink, selection, accentInk, border, healthy, error;
 [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
 void CaptionTheme() {
  if(!IsHandleCreated)return;
  int enabled=dark?1:0;
  try{DwmSetWindowAttribute(Handle,20,ref enabled,4);}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
 }
 protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);CaptionTheme();}
 static string ThemePreference {get{return Path.Combine(Path.GetDirectoryName(Engine.Cache),"theme.txt");}}
 static bool SystemDark() {
  try {return (int)Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)==0;}
  catch{return false;}
 }
 static int ReadTheme() {
  try {var t=File.ReadAllText(ThemePreference).Trim();return t=="light"?1:t=="dark"?2:0;}catch{return 0;}
 }
 void ThemeButton(Button b, bool major) {
  b.UseVisualStyleBackColor=false;
  b.BackColor=major?mint:surface;b.ForeColor=major?accentInk:ink;
  b.FlatAppearance.BorderColor=major?mint:border;
  b.FlatAppearance.BorderSize=major?0:1;
  b.FlatAppearance.MouseOverBackColor=major?(dark?Color.FromArgb(158,183,218):Color.FromArgb(54,77,109)):selection;
  b.FlatAppearance.MouseDownBackColor=selection;
  var q=b as QuietButton;
  if(q!=null){q.DisabledBack=background;q.DisabledText=muted;q.Edge=border;q.Invalidate();}
 }
 void ApplyTheme() {
  dark=theme.SelectedIndex==2||(theme.SelectedIndex==0&&SystemDark());
  background=dark?Color.FromArgb(20,23,32):Color.FromArgb(241,244,251);
  surface=dark?Color.FromArgb(29,34,47):Color.FromArgb(255,255,255);
  ink=dark?Color.FromArgb(240,243,255):Color.FromArgb(29,38,61);
  muted=dark?Color.FromArgb(180,191,218):Color.FromArgb(81,93,123);
  mint=dark?Color.FromArgb(174,192,253):Color.FromArgb(59,76,151);
  accentInk=dark?Color.FromArgb(22,31,60):Color.White;
  selection=dark?Color.FromArgb(43,53,80):Color.FromArgb(226,233,252);
  border=dark?Color.FromArgb(70,82,111):Color.FromArgb(202,211,233);
  healthy=dark?Color.FromArgb(157,186,165):Color.FromArgb(55,102,77);
  error=dark?Color.FromArgb(227,173,158):Color.FromArgb(136,67,51);
  BackColor=background;ForeColor=ink;hero.BackColor=surface;
  headline.ForeColor=proxyTitle.ForeColor=ink;CaptionTheme();proxyCard.BackColor=surface;proxyNote.ForeColor=muted;subtitle.ForeColor=themeCaption.ForeColor=ver.ForeColor=status.ForeColor=appVersion.ForeColor=heroMode.ForeColor=muted;
  automatic.ForeColor=autoSwitch.ForeColor=ink;theme.BackColor=surface;theme.ForeColor=ink;
  foreach(Button b in new[]{details,again,fastAll,refresh,telegram,connectTelegram,copyReport,appUpdate,appOptions,check,start,stop,download,admin})ThemeButton(b,b==fastAll||(b==telegram&&proxyReady));
  profiles.BackColor=surface;profiles.ForeColor=ink;actionHint.ForeColor=healthy;
  UpdateChips();
  grid.BackgroundColor=surface;grid.GridColor=background;grid.DefaultCellStyle.BackColor=surface;
  grid.DefaultCellStyle.ForeColor=ink;grid.DefaultCellStyle.SelectionBackColor=selection;grid.DefaultCellStyle.SelectionForeColor=ink;
  grid.ColumnHeadersDefaultCellStyle.BackColor=background;grid.ColumnHeadersDefaultCellStyle.ForeColor=muted;
  foreach(DataGridViewRow n in grid.Rows)for(int c=1;c<=3;c++)n.Cells[c].Style.ForeColor=
   (Convert.ToString(n.Cells[c].Value).StartsWith("ОК")||Convert.ToString(n.Cells[c].Value)=="Оба доступны")?healthy:Color.Empty;
  theme.Invalidate();Invalidate(true);
 }
 int Px(int n) {return (int)Math.Round(CurrentAutoScaleDimensions.Width*n/96f);}
 void SetDetails(bool show) {
  expanded=show;viewport.AutoScroll=!show;page.AutoSize=!show;page.Dock=show?DockStyle.Fill:DockStyle.Top;drawer.Visible=show;details.Text=show?"Скрыть результаты":"Результаты";
  var room=Screen.FromControl(this).WorkingArea;
  var sz=new Size(Math.Min(Px(show?800:520),room.Width-50),Math.Min(Px(show?715:511),room.Height-65));
  ClientSize=sz;
  // Keep the entire expanded window on the current screen.
  if(Visible)Location=new Point(Math.Max(room.Left,Math.Min(Left,room.Right-Width)),Math.Max(room.Top,Math.Min(Top,room.Bottom-Height)));
 }
 public PanelApp(bool demo=false,string updateBridge=null,bool updateOnShow=false) {
  preview=demo;this.updateBridge=updateBridge;
  Text="Zapret Panel · "+PanelUpdate.VersionText;StartPosition=FormStartPosition.CenterScreen;
  AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",10);
  MinimumSize=new Size(420,420);
  page.Dock=DockStyle.Fill;page.Padding=new Padding(16,12,16,12);page.ColumnCount=1;page.RowCount=6;
  page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
  for(int i=0;i<6;i++)page.RowStyles.Add(new RowStyle(i==5?SizeType.Percent:SizeType.AutoSize,i==5?100:0));
  viewport.Dock=DockStyle.Fill;viewport.Controls.Add(page);Controls.Add(viewport);
  header.Dock=DockStyle.Fill;header.AutoSize=true;header.ColumnCount=3;
  header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
  var title=Line("Zapret Panel",18,Color.Empty);title.Font=new Font("Segoe UI Semibold",18);title.Margin=new Padding(0,0,0,2);header.Controls.Add(title,0,0);
  themeCaption.Text="Тема";themeCaption.AutoSize=true;themeCaption.Anchor=AnchorStyles.Left;themeCaption.Margin=new Padding(0,0,8,0);header.Controls.Add(themeCaption,1,0);
  theme.FlatStyle=FlatStyle.Flat;theme.DropDownStyle=ComboBoxStyle.DropDownList;theme.Width=148;theme.Anchor=AnchorStyles.Right;theme.DrawMode=DrawMode.OwnerDrawFixed;theme.ItemHeight=20;theme.DropDownWidth=150;
  theme.DrawItem+=(sender,e)=>{
   if(e.Index<0)return;
   bool selected=(e.State&DrawItemState.Selected)!=0&&(e.State&DrawItemState.ComboBoxEdit)==0;using(var b=new SolidBrush(selected?selection:surface))e.Graphics.FillRectangle(b,e.Bounds);
   TextRenderer.DrawText(e.Graphics,Convert.ToString(theme.Items[e.Index]),theme.Font,e.Bounds,ink,TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
   e.DrawFocusRectangle();
  };
  theme.Items.AddRange(new object[]{"Системная","Светлая","Тёмная"});theme.SelectedIndex=preview?0:ReadTheme();header.Controls.Add(theme,2,0);
  page.Controls.Add(header,0,0);
  hero.Dock=DockStyle.Fill;hero.AutoSize=true;hero.Padding=new Padding(16,12,16,12);hero.Margin=new Padding(0,9,0,5);
  hero.ColumnCount=1;hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
  heroMode.Text="ПРОФИЛЬ ПОДКЛЮЧЕНИЯ";heroMode.AutoSize=true;heroMode.Anchor=AnchorStyles.None;heroMode.Font=new Font("Segoe UI Semibold",8);
  heroMode.Margin=new Padding(0,0,0,5);hero.Controls.Add(heroMode,0,0);
  headline.Font=new Font("Segoe UI",17,FontStyle.Bold);headline.Anchor=AnchorStyles.None;headline.AutoSize=true;headline.Margin=new Padding(0,0,0,4);hero.Controls.Add(headline,0,2);
  subtitle.AutoSize=true;subtitle.Anchor=AnchorStyles.None;subtitle.MaximumSize=new Size(385,0);subtitle.TextAlign=ContentAlignment.MiddleCenter;subtitle.Margin=new Padding(0,0,0,2);hero.Controls.Add(subtitle,0,3);
  progress.Style=ProgressBarStyle.Marquee;progress.MarqueeAnimationSpeed=25;progress.Height=6;progress.Dock=DockStyle.Fill;
  progress.Margin=new Padding(0,6,0,0);progress.Visible=false;hero.Controls.Add(progress,0,6);
  primary.Size=new Size(82,82);primary.Anchor=AnchorStyles.None;primary.Margin=new Padding(0,0,0,5);hero.Controls.Add(primary,0,1);
  actionHint.Font=new Font("Segoe UI Semibold",11);actionHint.AutoSize=true;actionHint.Anchor=AnchorStyles.None;actionHint.Margin=new Padding(0,5,0,5);hero.Controls.Add(actionHint,0,4);
  chips.AutoSize=true;chips.Anchor=AnchorStyles.None;chips.WrapContents=false;chips.Margin=new Padding(0,1,0,0);
  foreach(var label in new[]{discordChip,youtubeChip}){label.AutoSize=true;label.Padding=new Padding(7,5,7,5);label.Margin=new Padding(2,2,4,0);chips.Controls.Add(label);}
  SetupButton(refresh,"Проверить HTTPS",surface,ink);refresh.Margin=new Padding(3,0,0,1);chips.Controls.Add(refresh);hero.Controls.Add(chips,0,5);
  page.Controls.Add(hero,0,1);
  SetupButton(details,"Результаты",surface,ink);SetupButton(again,"Найти ALT",surface,ink);SetupButton(fastAll,"Быстрая проверка",mint,background);
  profiles.FlatStyle=FlatStyle.Flat;profiles.DropDownStyle=ComboBoxStyle.DropDownList;profiles.Width=166;profiles.Margin=new Padding(0,3,7,0);
  profiles.AccessibleName="Выбранный профиль";
  mainActions.Dock=DockStyle.Fill;mainActions.AutoSize=true;mainActions.Margin=new Padding(0,5,0,0);
  mainActions.Controls.AddRange(new Control[]{profiles,again,fastAll,details});
  page.Controls.Add(mainActions,0,2);

  autoSwitch.AutoSize=true;autoSwitch.Text="Автосмена ALT";autoSwitch.Margin=new Padding(0,4,0,7);
  var extras=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=1,Margin=new Padding(0)};
  extras.Controls.Add(autoSwitch,0,0);
  proxyCard.AutoSize=true;proxyCard.Dock=DockStyle.Fill;proxyCard.Padding=new Padding(12,9,10,7);proxyCard.Margin=new Padding(0,2,0,7);
  proxyCard.ColumnCount=2;proxyCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));proxyCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
  proxyTitle.Text="Telegram Desktop";proxyTitle.AutoSize=true;proxyTitle.Font=new Font("Segoe UI Semibold",11);proxyTitle.Margin=new Padding(0,4,8,2);
  proxyNote.AutoSize=true;proxyNote.Margin=new Padding(0,0,4,3);
  proxyNote.Text="Прокси в комплекте · выключен";
  proxyCard.Controls.Add(proxyTitle,0,0);proxyCard.Controls.Add(proxyNote,0,1);
  SetupButton(telegram,"Включить",surface,ink);SetupButton(connectTelegram,"Подключить Telegram",surface,ink);
  telegram.Margin=new Padding(0,0,0,2);connectTelegram.Margin=new Padding(0,0,0,2);
  telegram.Anchor=connectTelegram.Anchor=AnchorStyles.Right;
  proxyCard.Controls.Add(telegram,1,0);proxyCard.Controls.Add(connectTelegram,1,1);
  extras.Controls.Add(proxyCard,0,1);page.Controls.Add(extras,0,3);
  tip.SetToolTip(autoSwitch,"После двух сбоев подряд попробует другой ALT. Во время поиска связь может кратко прерваться.");
  telegram.Click+=async(s,e)=>await ToggleTelegram();
  connectTelegram.Click+=(s,e)=>{if(proxyReady&&proxyLink!=null)try{
   Process.Start(new ProcessStartInfo(proxyLink){UseShellExecute=true});
  }catch{proxyNote.Text="Telegram Desktop не открылся";}};
  autoSwitch.CheckedChanged+=(s,e)=>{if(!autoSwitch.Checked){gate.Reset();if(recovering)StopAction();}};
  tip.SetToolTip(fastAll,"Один проход по всем профилям. Discord и YouTube проверяются параллельно для каждого профиля.");
  tip.SetToolTip(discordChip,"Время до ответа HTTPS; не голосовой пинг.");
  tip.SetToolTip(youtubeChip,"Время до ответа HTTPS; не проверка воспроизведения видео.");
  var footer=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,Margin=new Padding(0)};
  footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
  status.AutoSize=true;status.Margin=new Padding(0,5,0,5);status.Anchor=AnchorStyles.Left;footer.Controls.Add(status,0,0);
  SetupButton(appUpdate,"Обновить приложение",surface,ink);appUpdate.Margin=new Padding(7,0,0,0);
  var appActions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0),Anchor=AnchorStyles.Right};
  appVersion.Text="v"+PanelUpdate.VersionText;appVersion.AutoSize=true;appVersion.Margin=new Padding(0,7,0,0);
  SetupButton(appOptions,"⋯",surface,ink);appOptions.MinimumSize=new Size(34,32);appOptions.Margin=new Padding(5,0,0,0);
  appOptions.AccessibleName="Настройки приложения";
  appActions.Controls.AddRange(new Control[]{appVersion,appUpdate,appOptions});
  footer.SetColumnSpan(status,2);footer.Controls.Add(appActions,0,1);footer.SetColumnSpan(appActions,2);
  page.Controls.Add(footer,0,4);
  Resize+=(sender,args)=>status.MaximumSize=new Size(Math.Max(Px(170),ClientSize.Width-Px(38)),0);
  appOptions.Click+=(s,e)=>ShowAppOptions();
  tip.SetToolTip(appUpdate,"Проверить новый релиз Zapret Panel. Не обновляет движок Flowseal.");
  appUpdate.Click+=async(s,e)=>await UpdatePanel();
  drawer.Dock=DockStyle.Fill;drawer.ColumnCount=1;drawer.RowCount=4;drawer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
  drawer.RowStyles.Add(new RowStyle(SizeType.AutoSize));drawer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
  drawer.RowStyles.Add(new RowStyle(SizeType.AutoSize));drawer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
  tools.Dock=DockStyle.Fill;tools.AutoSize=true;tools.Margin=new Padding(0,2,0,0);
  SetupButton(check,"Проверить все",surface,ink);SetupButton(start,"Включить выбранный",surface,ink);
  SetupButton(stop,"Остановить",surface,ink);SetupButton(download,"Обновить Flowseal",surface,ink);SetupButton(admin,"От администратора",surface,ink);
  SetupButton(copyReport,"Скопировать диагностику",surface,ink);
  copyReport.Click+=(s,e)=>CopyDiagnostics();
  tools.Controls.AddRange(new Control[]{check,start,stop,download,admin,copyReport});drawer.Controls.Add(tools,0,0);
  grid.Dock=DockStyle.Fill;grid.RowHeadersVisible=false;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
  grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;grid.MultiSelect=false;
  grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.EnableHeadersVisualStyles=false;grid.RowTemplate.Height=Px(26);
  grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;grid.ColumnHeadersHeight=Px(30);
  grid.BorderStyle=BorderStyle.None;
  foreach(string c in new[]{"Профиль","Discord","YouTube","Итог"})grid.Columns.Add(c,c);
  grid.Columns[0].FillWeight=205;grid.Columns[3].FillWeight=125;drawer.Controls.Add(grid,0,1);
  automatic.AutoSize=true;automatic.Text="Загружать стабильные обновления автоматически";automatic.Checked=!preview&&!File.Exists(Preference);
  automatic.Margin=new Padding(0,5,0,2);drawer.Controls.Add(automatic,0,2);
  ver.AutoSize=true;ver.Margin=new Padding(0,1,0,0);drawer.Controls.Add(ver,0,3);page.Controls.Add(drawer,0,5);
  details.Click+=(s,e)=>SetDetails(!expanded);
  again.Click+=async(s,e)=>await Scan(true);
  fastAll.Click+=async(s,e)=>await Scan(true,true);
  refresh.Click+=async(s,e)=>await RefreshNetwork();
  profiles.SelectedIndexChanged+=(s,e)=>{UpdateChips();RefreshButtons();};
  primary.Click+=async(s,e)=>{
   if(cancel!=null||live!=null){StopAction();return;}
   if(engine==null){await Download(true);return;}
   if(!IsAdmin()){Elevate();return;}
   var selected=profiles.SelectedItem as Entry;
   if(selected!=null){await StartProfile(selected.File);return;}
   if(recommendation!=null){await StartProfile(recommendation);return;}
   await Scan(true);
  };
  theme.SelectedIndexChanged+=(s,e)=>{
   ApplyTheme();
   if(!preview)try{Directory.CreateDirectory(Path.GetDirectoryName(ThemePreference));File.WriteAllText(ThemePreference,new[]{"system","light","dark"}[theme.SelectedIndex]);}catch(IOException){}catch(UnauthorizedAccessException){}
  };
  ApplyTheme();SetDetails(false);
  check.Click+=async(s,e)=>await Scan(false);start.Click+=async(s,e)=>await StartSelected();
  stop.Click+=(s,e)=>StopAction();
  download.Click+=async(s,e)=>await Download(true);
  admin.Click+=(s,e)=>Elevate();
  automatic.CheckedChanged+=async(s,e)=>{try{Directory.CreateDirectory(Path.GetDirectoryName(Preference));if(automatic.Checked){if(File.Exists(Preference))File.Delete(Preference);await Download(false);}else File.WriteAllText(Preference,"off");}catch(Exception ex){status.Text=ex.Message;}};
  grid.SelectionChanged+=(s,e)=>RefreshButtons();
  engine=preview?null:Engine.ReadCache();Populate();
  status.Text=engine==null?"Выбери действие, чтобы начать.": "Выбери профиль или запусти проверку.";
  if(!preview)InitTray();
  Shown+=async(s,e)=>{
   SetDetails(false);
   if(updateOnShow&&!preview){await UpdatePanel();return;}
   if(automatic.Checked&&!preview)await Download(false);
  };
  updates.Interval=6*60*60*1000;updates.Tick+=async(s,e)=>{if(automatic.Checked)await Download(false);};if(!preview)updates.Start();
  heartbeat.Interval=1200;heartbeat.Tick+=(s,e)=>{if(live!=null&&!working&&!recovering&&engine!=null&&!engine.Running()){if(autoSwitch.Checked&&gate.SeenHealthy&&DateTime.UtcNow>=retryAfter){BeginInvoke(new Action(async()=>await Recover()));}else{StopLive();status.Text="Процесс профиля завершился.";RefreshButtons();}}};if(!preview)heartbeat.Start();
  monitor.Interval=30000;monitor.Tick+=async(s,e)=>{if(autoSwitch.Checked)await RefreshNetwork(true);};if(!preview)monitor.Start();
  proxyWatch.Interval=1000;proxyWatch.Tick+=(s,e)=>{if(!telegramBusy&&proxyReady&&!ProxyAlive()){StopProxy();proxyNote.Text="Прокси завершился";RefreshButtons();}};if(!preview)proxyWatch.Start();
  FormClosing+=(s,e)=>{
   if(!preview&&!exitRequested&&e.CloseReason==CloseReason.UserClosing&&tray!=null){
    e.Cancel=true;Hide();
    if(!trayNotified){trayNotified=true;tray.ShowBalloonTip(2200,"Zapret Panel","Панель остаётся у часов. Чтобы остановить её, выбери «Выход».",ToolTipIcon.Info);}
    return;
   }
   if(e.CloseReason==CloseReason.UserClosing&&(appUpdating||working||recovering)){
    e.Cancel=true;if(recovering)abortRecovery=true;if(cancel!=null)cancel.Cancel();return;
   }
   closing=true;StopProxy();StopLive();
  };
  Activated+=(s,e)=>{if(theme.SelectedIndex==0&&dark!=SystemDark())ApplyTheme();};
  RefreshButtons();
 }
 static string NameOf(string profile) {
  if(String.IsNullOrEmpty(profile))return "";
  string p=Path.GetFileNameWithoutExtension(profile);
  if(p.StartsWith("general (",StringComparison.OrdinalIgnoreCase)&&p.EndsWith(")"))p=p.Substring(9,p.Length-10);
  return p=="general"?"General":p;
 }
 void Elevate() {
  try {
   if(proxyReady||telegramBusy||appUpdating){status.Text="Останови прокси или дождись обновления перед перезапуском.";return;}
   Process.Start(new ProcessStartInfo(Application.ExecutablePath){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Application.ExecutablePath)});
   CloseWindow();
  }
  catch(System.ComponentModel.Win32Exception){status.Text="Windows не дала права администратора. Подтверди запрос UAC и повтори.";}
 }
 void StopAction() {
  if(recovering)abortRecovery=true;
  if(cancel!=null){cancel.Cancel();status.Text="Останавливаю проверку…";}
  else if(live!=null&&!working){StopLive();status.Text="Профиль остановлен.";}
  RefreshButtons();
 }
 void RefreshButtons() {
  bool enabled=engine!=null&&IsAdmin()&&!working;
  check.Enabled=enabled&&live==null;start.Enabled=enabled&&live==null&&grid.CurrentRow!=null;
  stop.Enabled=live!=null||cancel!=null;download.Enabled=!updating;admin.Visible=!IsAdmin();admin.Enabled=!working&&live==null;

  progress.Visible=working||updating;
  again.Enabled=fastAll.Enabled=engine!=null&&IsAdmin()&&!working&&live==null;
  profiles.Enabled=!working&&!recovering&&live==null;
  appUpdate.Enabled=!appUpdating&&!preview;appOptions.Enabled=!appUpdating&&!preview;
  telegram.Enabled=!telegramBusy&&!preview&&!appUpdating;
  if(appUpdating){primary.Enabled=false;again.Enabled=false;fastAll.Enabled=false;admin.Enabled=false;check.Enabled=false;start.Enabled=false;}
  telegram.Text=telegramBusy?"Запуск…":proxyReady?"Выключить":"Включить";
  connectTelegram.Enabled=proxyReady&&!telegramBusy;ThemeButton(telegram,proxyReady);
  refresh.Enabled=live!=null&&!working&&!refreshing&&!recovering;
  primary.Enabled=!preview&&!appUpdating&&(!recovering||cancel!=null)&&(!working||cancel!=null)&&!(updating&&engine==null);
  if(cancel!=null){headline.Text="Идёт проверка";subtitle.Text="Профили проверяются по одному. Ничего не включится само.";primary.Text="Отменить проверку";}
  else if(working){headline.Text="Запуск профиля…";subtitle.Text="Жду запуска Flowseal.";primary.Text="Запуск…";}
  else if(live!=null){headline.Text="Активен "+NameOf(activeProfile);subtitle.Text="Крестик свернёт окно в трей. Профиль продолжит работу.";primary.Text="Остановить";}
  else if(engine==null){headline.Text="Flowseal не загружен";subtitle.Text="Движок скачивается из официального релиза Flowseal.";primary.Text=updating?"Загрузка…":"Загрузить Flowseal";}
  else if(!IsAdmin()&&!preview){headline.Text="Выключено";subtitle.Text="Для поиска и запуска Windows запросит права администратора.";primary.Text="Разрешить запуск";}
  else if(recommendation!=null){headline.Text="Найден "+NameOf(recommendation);subtitle.Text="Оба HTTPS-адреса ответили. Профиль пока выключен.";primary.Text="Включить "+NameOf(recommendation);}
  else {headline.Text="Выключено";subtitle.Text="Выбери профиль или запусти поиск.";primary.Text="Найти рабочий ALT";}
  var chosen=profiles.SelectedItem as Entry;if(chosen!=null&&!working&&live==null&&(IsAdmin()||preview))primary.Text="Включить "+NameOf(chosen.File);
  actionHint.Text=primary.Text;primary.AccessibleName=primary.Text;tip.SetToolTip(primary,primary.Text);
  primary.FillColor=live!=null?mint:selection;primary.RingColor=live!=null?selection:background;primary.GlyphColor=live!=null?accentInk:ink;primary.Invalidate();UpdateChips();
  UpdateTray();
  ver.Text=engine==null?"Движок не загружен":("Flowseal  "+engine.Tag+(pending==null?"":"   ·   Готово обновление "+pending.Tag));
 }
 void Populate() {
  grid.Rows.Clear();profiles.Items.Clear(); lastReportTag=null; recommendation=null;
  if(engine!=null)foreach(string x in engine.Profiles()){grid.Rows.Add(x,"—","—","Не проверен");profiles.Items.Add(new Entry{File=x});}
  RefreshButtons();
 }
 void Adopt() {if(pending!=null&&!working&&!recovering&&live==null){engine=pending;pending=null;Populate();}}
 void StopLive() {if(live!=null){live.Dispose();live=null;}activeProfile=null;liveReadings=null;Adopt();}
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
 async Task StartSelected() {if(grid.CurrentRow!=null)await StartProfile((string)grid.CurrentRow.Cells[0].Value);}
 async Task StartProfile(string profile) {
  if(engine==null||working||live!=null||!IsAdmin())return;
  working=true;RefreshButtons();
  try{live=engine.Start(profile);if(!await engine.WaitReady(CancellationToken.None))throw new InvalidOperationException("Процесс Flowseal не запустился или сразу завершился.");
   activeProfile=profile;liveReadings=null;gate.Reset();status.Text="Профиль запущен. «Проверить HTTPS» покажет результат.";
   BeginInvoke(new Action(async()=>await RefreshNetwork()));
  }catch(Exception e){StopLive();status.Text=e.Message;}
  finally{working=false;Adopt();RefreshButtons();}
 }
 static string Probe(string url,CancellationToken cancel,int timeout) {
  if(cancel.IsCancellationRequested)return "Отменено";
  var elapsed=Stopwatch.StartNew();
  try {
   var req=(HttpWebRequest)WebRequest.Create(url);req.Timeout=timeout;req.ReadWriteTimeout=timeout;
   req.Proxy=null;req.KeepAlive=false;req.AllowAutoRedirect=false;req.UserAgent="ZapretPanel/0.1";
   using(cancel.Register(()=>req.Abort()))using(var r=(HttpWebResponse)req.GetResponse()) return (int)r.StatusCode==200||(int)r.StatusCode==204?"HTTP "+(int)r.StatusCode+" | "+elapsed.ElapsedMilliseconds:"HTTP "+(int)r.StatusCode;
  }catch(WebException e){using(var r=e.Response as HttpWebResponse){if(r!=null)return "HTTP "+(int)r.StatusCode;}return cancel.IsCancellationRequested?"Отменено":e.Status==WebExceptionStatus.Timeout?"Тайм-аут":"Нет связи";}
 }
 static async Task<string[]> Pair(CancellationToken t,int timeout) {
  return await Task.WhenAll(Task.Run(()=>Probe("https://discord.com/api/v10/gateway",t,timeout)),Task.Run(()=>Probe("https://www.youtube.com/generate_204",t,timeout)));
 }
 static bool YouOk(string s) {return s.StartsWith("HTTP 204 | ",StringComparison.Ordinal);}
 static bool DiscordOk(string s) {return s.StartsWith("HTTP 200 | ",StringComparison.Ordinal);}
 static int DelayOf(string s) {
  var p=s.LastIndexOf(" | ",StringComparison.Ordinal);int ms;
  return p>=0&&int.TryParse(s.Substring(p+3),out ms)?ms:Int32.MaxValue;
 }
 static string ResultText(string s,bool ok) {return ok?"ОК · "+DelayOf(s)+" мс":s.Split('|')[0].Trim();}
 static string ChipText(string service,string s,bool active) {
  if(s==null||s=="—")return service+" · —";
  return service+" · "+s.Replace("ОК · ","");
 }
 void UpdateChips() {
  string d=null,y=null;var picked=profiles.SelectedItem as Entry;
  if(liveReadings!=null&&live!=null){d=ResultText(liveReadings[0],DiscordOk(liveReadings[0]));y=ResultText(liveReadings[1],YouOk(liveReadings[1]));}
  else if(live==null&&picked!=null)foreach(DataGridViewRow n in grid.Rows)if((string)n.Cells[0].Value==picked.File){d=Convert.ToString(n.Cells[1].Value);y=Convert.ToString(n.Cells[2].Value);break;}
  discordChip.Text=ChipText("Discord",d,live!=null);youtubeChip.Text=ChipText("YouTube",y,live!=null);
  foreach(var x in new[]{discordChip,youtubeChip})x.BackColor=background;
  discordChip.ForeColor=ChipColor(d);youtubeChip.ForeColor=ChipColor(y);
 }
 Color ChipColor(string reading){
  if(String.IsNullOrEmpty(reading)||reading=="—")return muted;
  return reading.StartsWith("ОК")?healthy:error;
 }
 async Task RefreshNetwork(bool watch=false) {
  if(live==null||working||refreshing||recovering)return;
  var running=live;bool switchNow=false;refreshing=true;RefreshButtons();
  try {
   var res=await Pair(CancellationToken.None,3500);
   if(IsDisposed||closing||live!=running)return;
   liveReadings=res;lastNetworkCheck=refreshedAt=DateTime.Now;
   int failed=(DiscordOk(res[0])?0:1)|(YouOk(res[1])?0:2);
   if(watch||failed==0)switchNow=gate.Sample(failed)&&watch&&autoSwitch.Checked&&DateTime.UtcNow>=retryAfter;
   if(!watch)status.Text="HTTPS проверен в "+refreshedAt.ToString("HH:mm:ss")+". Это не пинг голосового чата.";
   else if(failed!=0&&gate.SeenHealthy&&!switchNow) status.Text="Один из HTTPS-адресов не отвечает. Перепроверю.";
  }finally{refreshing=false;if(!closing&&!IsDisposed)RefreshButtons();}
  if(switchNow&&!closing&&live==running)await Recover();
 }
 static string Preferred() {try{return File.Exists(LastProfile)?File.ReadAllText(LastProfile).Trim():"";}catch{return "";}}
 static void Remember(string profile) {try{Directory.CreateDirectory(Path.GetDirectoryName(LastProfile));File.WriteAllText(LastProfile,profile);}catch(IOException){}catch(UnauthorizedAccessException){}}
 static string SpeedLabel(int tested,int total,bool quick) {return (quick?"Быстрый поиск":"Полная проверка")+"  "+tested+"/"+total;}


 bool BusyForInstall(){return live!=null||cancel!=null||proxyReady||telegramBusy||recovering||working;}
 void CopyDiagnostics(){
  var report=new StringBuilder("Zapret Panel "+PanelUpdate.VersionText).AppendLine().AppendLine(ver.Text)
   .AppendLine("Права администратора: "+(IsAdmin()?"да":"нет"))
   .AppendLine("Профиль: "+(live==null?"выключен":NameOf(activeProfile)))
   .AppendLine("Локальный прокси: "+(proxyReady?"запущен":"выключен"))
   .AppendLine("Последняя проверка HTTPS: "+(lastNetworkCheck==default(DateTime)?"не было":lastNetworkCheck.ToString("g")))
   .AppendLine("Последняя распознанная проблема: "+lastIssue).AppendLine("Обновление приложения: "+updateReport).AppendLine(discordChip.Text+" · "+youtubeChip.Text);
  foreach(DataGridViewRow row in grid.Rows)
   report.AppendLine(String.Join(" | ",new[]{NameOf(Convert.ToString(row.Cells[0].Value)),Convert.ToString(row.Cells[1].Value),Convert.ToString(row.Cells[2].Value),Convert.ToString(row.Cells[3].Value)}));
  try{Clipboard.SetText(report.ToString());status.Text="Диагностика скопирована без личных путей и настроек прокси.";}
  catch{status.Text="Буфер обмена занят. Попробуй ещё раз.";}
 }
 ContextMenuStrip appOptionsMenu;
 void ShowAppOptions(){
  if(appOptionsMenu!=null){appOptionsMenu.Show(appOptions,new Point(0,appOptions.Height));return;}
  var menu=appOptionsMenu=new ContextMenuStrip();
  FormClosed+=(sender,args)=>{menu.Close();menu.Dispose();};
  menu.Items.Add("Создать ярлык на рабочем столе",null,(s,e)=>{
   try{PanelUpdate.WriteShortcut(Application.ExecutablePath);status.Text="Готово: ярлык «Zapret Panel — запуск» на рабочем столе.";}
   catch(Exception ex){ShowUpdateResult(PanelUpdate.Explain(ex),MessageBoxIcon.Warning);}
  });
  var back=menu.Items.Add("Вернуться к предыдущей версии",null,(s,e)=>
   BeginInvoke(new Action(()=>Rollback(PanelUpdate.Previous()))));
  menu.Opening+=(s,e)=>back.Enabled=PanelUpdate.Previous()!=null;
  menu.Items.Add("Скопировать диагностику",null,(s,e)=>CopyDiagnostics());
  menu.Show(appOptions,new Point(0,appOptions.Height));
 }
 void Rollback(string prior){
  if(prior==null||appUpdating)return;
  if(BusyForInstall()){ShowUpdateResult("Сначала останови проверку, профиль и локальный прокси.",MessageBoxIcon.Information);return;}
  if(MessageBox.Show(this,"Переключить ярлык и открыть предыдущую версию? Файлы текущей останутся.","Возврат к предыдущей версии",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
  try{PanelUpdate.VerifyPrevious(prior);PanelUpdate.SwitchVersion(prior);CloseWindow();}
  catch(Exception e){ShowUpdateResult(PanelUpdate.Explain(e),MessageBoxIcon.Warning);}
 }
 void ShowUpdateResult(string message,MessageBoxIcon icon){
  status.Text=message;
  MessageBox.Show(this,message,"Обновление Zapret Panel",MessageBoxButtons.OK,icon);
 }
 async Task UpdatePanel(){
  if(appUpdating||closing||preview)return;
  appUpdating=true;appUpdate.Text="Проверяю…";RefreshButtons();
  try{
   updateReport="Проверка…";
   var release=await Task.Run(()=>PanelUpdate.Check());
   if(release==null){
    updateReport="Версия "+PanelUpdate.VersionText+" актуальна";
    ShowUpdateResult(updateReport+".",MessageBoxIcon.Information);return;
   }
   string found="Доступна версия "+release.Version.ToString(3)+".";
   updateReport=found;
   if(BusyForInstall()){
    ShowUpdateResult(found+" Для установки останови проверку, профиль и локальный прокси, затем нажми кнопку ещё раз.",MessageBoxIcon.Information);
    return;
   }
   if(IsAdmin()){
    if(MessageBox.Show(this,found+" Открыть установку без прав администратора?","Обновление Zapret Panel",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
    bool signalled=false;
    if(updateBridge!=null)try{
     using(var signal=EventWaitHandle.OpenExisting(updateBridge))signalled=signal.Set();
    }catch(WaitHandleCannotBeOpenedException){}catch(UnauthorizedAccessException){}
    if(!signalled)await StartupBridge.OpenUpdateFromDesktop();
    appUpdating=false;CloseWindow();return;
   }
   if(MessageBox.Show(this,found+" Скачать, переключить ярлык и открыть её? Текущая копия останется.","Обновление Zapret Panel",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
   IProgress<int> progressUpdate=new Progress<int>(p=>{if(appUpdating)appUpdate.Text="Загрузка "+p+" %";});
   var next=await Task.Run(()=>PanelUpdate.Install(release,p=>progressUpdate.Report(p)));
   PanelUpdate.SwitchVersion(next);
   appUpdating=false;CloseWindow();
  }catch(Exception e){updateReport=PanelUpdate.Explain(e);ShowUpdateResult(updateReport,MessageBoxIcon.Warning);}
  finally{appUpdating=false;if(!closing&&!IsDisposed){appUpdate.Text="Обновить приложение";RefreshButtons();}}
 }
 bool ProxyAlive() {try{return proxyProcess!=null&&!proxyProcess.HasExited;}catch{return false;}}
 void StopProxy() {
  proxyReady=false;proxyLink=null;
  if(proxyJob!=null){proxyJob.Dispose();proxyJob=null;}
  if(proxyProcess!=null){proxyProcess.Dispose();proxyProcess=null;}
 }
 async Task ToggleTelegram() {
  if(telegramBusy||preview)return;
  if(proxyReady){StopProxy();proxyNote.Text="Прокси выключен";RefreshButtons();return;}
  telegramBusy=true;RefreshButtons();proxyNote.Text="Проверяю комплектный файл…";
  try{
   var exe=await Task.Run(()=>TelegramApp.GetVerified());
   if(closing||IsDisposed)return;
   if(TelegramApp.ExistingProxy()){
    lastIssue="Другая копия TG WS Proxy уже запущена";
    throw new InvalidOperationException("Другая копия TG WS Proxy уже запущена. Закрой её в трее и повтори.");
   }
   if(TelegramApp.PortListening()){
    lastIssue="Локальный порт 1443 занят";
    throw new InvalidOperationException("Локальный порт 1443 занят. Освободи порт или останови программу, которая его использует, и повтори.");
   }
   proxyLink=TelegramApp.Setup(exe);
   proxyJob=new Job();
   proxyProcess=Process.Start(new ProcessStartInfo(exe,"--portable"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)});
   try{proxyJob.Add(proxyProcess);}catch{if(ProxyAlive())proxyProcess.Kill();throw;}
   for(int n=0;n<60;n++){
    await Task.Delay(250);
    if(closing||IsDisposed)return;
    if(!ProxyAlive())throw new InvalidOperationException("Компонент завершился при запуске.");
    if(TelegramApp.PortListening()){proxyReady=true;lastIssue="Нет";proxyNote.Text="Локальный прокси запущен";return;}
   }
   throw new TimeoutException("Нет ответа на локальном порту 1443.");
  }catch(Exception e){
   StopProxy();
   if(!closing&&!IsDisposed){proxyNote.Text="Не удалось запустить прокси";status.Text=e.Message;}
  }finally{telegramBusy=false;if(!closing&&!IsDisposed)RefreshButtons();}
 }
 async Task Recover() {
  if(recovering||working||!autoSwitch.Checked||live==null||DateTime.UtcNow<retryAfter)return;
  recovering=true;abortRecovery=false;retryAfter=DateTime.UtcNow.AddMinutes(5);
  string previous=activeProfile;
  try {
   StopLive();RefreshButtons();status.Text="Проверяю запасной ALT. Связь может кратко прерваться.";
   for(int i=0;i<20&&engine.Running()&&!abortRecovery;i++)await Task.Delay(80);
   if(abortRecovery||!autoSwitch.Checked||closing)return;
   await Scan(true,false,previous);
   if(abortRecovery||!autoSwitch.Checked||closing)return;
   string next=recommendation??previous;
   if(next==null)return;
   await StartProfile(next);
   if(live!=null)status.Text=next==previous?"Запасной ALT не подтверждён. Возвращён "+NameOf(previous)+".":"Автосмена: "+NameOf(previous)+" → "+NameOf(next)+".";
  }catch(Exception e){status.Text="Автосмена не удалась: "+e.Message;}
  finally{recovering=false;Adopt();RefreshButtons();}
 }
 async Task Scan(bool fast,bool all=false,string exclude=null) {
  if(engine==null||live!=null||working||!IsAdmin())return;
  if(Engine.ExternalRunning()){lastIssue="Активна другая копия Zapret";status.Text="Уже есть активная копия Zapret. Останови её вручную перед тестом.";return;}
  recommendation=null;working=true;cancel=new CancellationTokenSource();var t=cancel.Token;RefreshButtons();
  int best=-1;var scores=new Dictionary<DataGridViewRow,int>();var winners=new List<DataGridViewRow>();
  try {
   foreach(DataGridViewRow row in grid.Rows)for(int c=1;c<=3;c++){row.Cells[c].Value=c==3?"Не проверен":"—";row.Cells[c].Style.ForeColor=Color.Empty;}
   status.Text="Проверяю связь без профиля…";
   var baseline=await Pair(t,fast?2000:4500); t.ThrowIfCancellationRequested();lastNetworkCheck=DateTime.Now;
   int tested=0;
   var previous=Preferred();
   foreach(DataGridViewRow row in grid.Rows.Cast<DataGridViewRow>().Where(x=>!String.Equals((string)x.Cells[0].Value,exclude,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>fast&&String.Equals((string)x.Cells[0].Value,previous,StringComparison.OrdinalIgnoreCase)?0:1)) {
    tested++;
    t.ThrowIfCancellationRequested();string profile=(string)row.Cells[0].Value;
    status.Text=(all?"Быстро все  "+tested+"/"+grid.Rows.Count:SpeedLabel(tested,grid.Rows.Count,fast))+": "+NameOf(profile);
    try {
     using(var j=engine.Start(profile)) {
      if(!await engine.WaitReady(t)) {row.Cells[3].Value="Не запустился";continue;}
      var res=await Pair(t,fast?2000:4500); t.ThrowIfCancellationRequested();lastNetworkCheck=DateTime.Now;
      bool d=DiscordOk(res[0]), y=YouOk(res[1]);
      if(d&&y&&!all){var repeat=await Pair(t,fast?2600:4500);t.ThrowIfCancellationRequested();d=DiscordOk(repeat[0]);y=YouOk(repeat[1]);res=repeat;}
      row.Cells[1].Value=ResultText(res[0],d);row.Cells[2].Value=ResultText(res[1],y);row.Cells[3].Value=d&&y?"2 из 2":d||y?"1 из 2":"0 из 2";
      if(d)row.Cells[1].Style.ForeColor=mint;if(y)row.Cells[2].Style.ForeColor=healthy;
      int score=(d?1:0)+(y?1:0);
      if(score>best){best=score;winners.Clear();} if(score==best)winners.Add(row);
      if(score==2)scores[row]=Math.Max(DelayOf(res[0]),DelayOf(res[1]));
      UpdateChips();
      if(fast&&!all&&score==2){Remember(profile);break;}
     }
    }catch(InvalidOperationException){throw;}
    for(int i=0;i<15&&engine.Running();i++)await Task.Delay(80,t);
    if(engine.Running())throw new InvalidOperationException("Предыдущий профиль не завершился. Следующий не запущен.");
   }
   if(best>0) {
    if(all&&best==2)winners=winners.OrderBy(x=>scores[x]).ToList();
    foreach(var row in winners){row.Cells[3].Style.ForeColor=mint;if(best==2)row.Cells[3].Value="Оба доступны";}
    grid.CurrentCell=winners[0].Cells[0];
    if(best==2&&!(DiscordOk(baseline[0])&&YouOk(baseline[1]))){recommendation=(string)winners[0].Cells[0].Value;Remember(recommendation);profiles.SelectedItem=profiles.Items.Cast<Entry>().FirstOrDefault(x=>x.File==recommendation);}
   }
   lastReportTag=engine.Tag;
   status.Text=(DiscordOk(baseline[0])&&YouOk(baseline[1]))?"Оба адреса отвечали и без Zapret. Тест не доказал, что профиль нужен.":all?("Быстрый проход: "+tested+" из "+grid.Rows.Count+". Профиль не включён."):fast&&best==2?("Подходящий профиль найден. Проверено "+tested+" из "+grid.Rows.Count+". Он не оставлен включённым."):best>0?"Готово. Лучшие ответы подсвечены. Ни один профиль не оставлен включённым.":fast?"Быстрый поиск не нашёл профиль. Попробуй полную проверку с более длинным тайм-аутом.":"Ни один профиль не прошёл проверку HTTPS.";
  } catch(OperationCanceledException){if(recovering)abortRecovery=true;status.Text="Проверка остановлена. Профиль не оставлен включённым.";}
  catch(Exception e){status.Text="Проверка остановлена: "+e.Message;}
  finally{cancel.Dispose();cancel=null;working=false;Adopt();RefreshButtons();}
 }
 public static void RenderPreview(string folder) {
  using(var f=new PanelApp(true)){
   f.CreateControl();f.SetDetails(false);
   foreach(int t in new[]{1,2}){
    f.theme.SelectedIndex=t;
    using(var bitmap=new Bitmap(f.Width,f.Height)){
     f.DrawToBitmap(bitmap,new Rectangle(0,0,f.Width,f.Height));
     bitmap.Save(Path.Combine(folder,t==1?"Светлая тема.png":"Тёмная тема.png"));
    }
   }
  }
 }
 static double Luminance(Color color){
  Func<byte,double> linear=b=>b<=10?b/3294.6:Math.Pow((b/255.0+0.055)/1.055,2.4);
  return .2126*linear(color.R)+.7152*linear(color.G)+.0722*linear(color.B);
 }
 static double Contrast(Color a,Color b){
  double x=Luminance(a),y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
 }
 public static void SelfTest() {
  using(var f=new PanelApp(true)) {
   using(var g=f.CreateGraphics()) { if(g.DpiX<96)throw new Exception("DPI"); Console.WriteLine("DPI="+g.DpiX); }
   if(f.grid.Columns.Count!=4||f.check.Text!="Проверить все"||f.primary.Text!="Загрузить Flowseal"||f.start.Text!="Включить выбранный")throw new Exception("UI");
   f.theme.SelectedIndex=1; if(f.dark||f.BackColor.R<220)throw new Exception("Light theme");
   f.theme.SelectedIndex=2; if(!f.dark||f.BackColor.R>40)throw new Exception("Dark theme");
   if(Contrast(f.ink,f.surface)<4.5||Contrast(f.muted,f.background)<4.5||Contrast(f.accentInk,f.mint)<4.5)throw new Exception("Dark contrast");
   f.theme.SelectedIndex=1;
   if(Contrast(f.ink,f.surface)<4.5||Contrast(f.muted,f.background)<4.5||Contrast(f.accentInk,f.mint)<4.5)throw new Exception("Light contrast");
   var compact=f.ClientSize;
   if(!f.proxyCard.Visible&&f.Visible)throw new Exception("Proxy card");
   if(f.connectTelegram.Enabled||f.proxyNote.Text!="Прокси в комплекте · выключен")throw new Exception("Proxy initial state");
   f.SetDetails(true); if(!f.expanded||f.ClientSize.Height<=compact.Height)throw new Exception("Details");
   f.SetDetails(false); if(f.expanded||f.ClientSize.Height!=compact.Height)throw new Exception("Compact");
   var mock=new Engine{Root="",Tag="2.0.0"};
   f.engine=mock;f.recommendation="general (ALT3).bat";f.RefreshButtons();
   if(f.headline.Text!="Найден ALT3"||f.primary.Text!="Включить ALT3")throw new Exception("Recommendation");
   f.activeProfile="general (ALT3).bat";
   using(var group=new Job()){f.live=group;f.RefreshButtons();if(f.primary.Text!="Остановить")throw new Exception("Active");f.live=null;}
   var loss=new FailureGate();
   if(loss.Sample(1)||loss.Sample(1)||loss.Sample(0)||loss.Sample(1)||loss.Sample(2)||!loss.Sample(2)||loss.Sample(0)||loss.Sample(2))throw new Exception("Failover guard");
   if(TelegramApp.AssetName("AMD64")!="TgWsProxy_windows.exe"||TelegramApp.AssetName("ARM64")!="TgWsProxy_windows_arm64.exe"||TelegramApp.AssetName("x86")!=null)throw new Exception("Telegram assets");
   if(!YouOk("HTTP 204 | 121")||YouOk("HTTP 403")||ResultText("HTTP 200 | 87",true)!="ОК · 87 мс")throw new Exception("HTTPS classification");
   using(var j=new Job()){}
   var launch="start \"zapret: %~n0\" /min \"%BIN%winws2.exe\" --dummy ^\r\n--arg";
   if(Engine.QuietProfile(launch)!="start \"\" /b \"%BIN%winws2.exe\" --dummy ^\r\n--arg")throw new Exception("Quiet profile");
   var dto=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>("{\"assets\":[{\"name\":\"other.zip\"},{\"name\":\"zapret-discord-youtube-2.0.0.zip\",\"size\":123}]}");
   if(Convert.ToInt32(Engine.FindAsset(dto,"zapret-discord-youtube-2.0.0.zip")["size"])!=123)throw new Exception("Release JSON");
   var root=Path.Combine(Path.GetTempPath(),"ZapretPanel-test-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(root);
   try {
    var uri=TelegramApp.Setup(Path.Combine(root,"fixture.exe"));
    if(!Regex.IsMatch(uri,@"^tg://proxy\?server=127\.0\.0\.1&port=1443&secret=dd[0-9a-f]{32}$")||
     TelegramApp.Setup(Path.Combine(root,"fixture.exe"))!=uri||
     !File.Exists(Path.Combine(root,"TgWsProxy_data",".first_run_done_mtproto")))throw new Exception("Telegram setup");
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
