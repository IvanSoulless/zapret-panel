using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Windows.Forms;
[assembly:AssemblyTitle("Zapret Panel - single-file launcher")]
[assembly:AssemblyProduct("Zapret Panel Launcher")]
[assembly:AssemblyVersion("1.0.4.0")]
[assembly:AssemblyFileVersion("1.0.4.0")]
static class BundleLauncher {
 const string BundleName="ZapretPanel.Package";
 const string Version="1.0.4";
 const string BundleHash="952edde6ead7826fceb88d73affb47f7845cee40e01e8a0a8bc1e0c2f2aff3c1";
 static readonly string[] Names={"ZapretPanel.exe","Инструкция.txt","Telegram/LICENSE.txt","Telegram/TgWsProxy_windows.exe"};
 static string Local(string folder,string entry){return Path.Combine(folder,entry.Replace('/',Path.DirectorySeparatorChar));}
 static string Hash(Stream stream){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
 static string HashFile(string file){using(var stream=File.OpenRead(file))return Hash(stream);}
 static void CheckDirectory(string path){
  if(Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
   throw new IOException("Папка установки перенаправлена. Выбери ZIP, чтобы установить программу вручную.");
 }
 static Dictionary<string,ZipArchiveEntry> GetEntries(ZipArchive zip){
  var files=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
  long total=0;
  foreach(var entry in zip.Entries){
   if(!Names.Contains(entry.FullName)||files.ContainsKey(entry.FullName)||entry.Length<=0||entry.Length>96*1024*1024-total)
    throw new InvalidDataException("Состав встроенного архива не совпал.");
   total+=entry.Length;files.Add(entry.FullName,entry);
  }
  if(files.Count!=Names.Length)throw new InvalidDataException("Встроенный архив неполный.");
  return files;
 }
 static bool Matches(string root,Dictionary<string,ZipArchiveEntry> files){
  try{
   CheckDirectory(root);CheckDirectory(Local(root,"Telegram"));
   foreach(var f in files){
    var path=Local(root,f.Key);
    if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length!=f.Value.Length)return false;
    using(var packed=f.Value.Open())if(Hash(packed)!=HashFile(path))return false;
   }
   return true;
  }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 static void Clean(string dir){
  foreach(string name in Names){
   string path=Local(dir,name);
   try{if(File.Exists(path))File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
  }
  foreach(string path in new[]{Local(dir,"Telegram"),dir})try{if(Directory.Exists(path))Directory.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static void WriteFiles(string stage,Dictionary<string,ZipArchiveEntry> files){
  Directory.CreateDirectory(Local(stage,"Telegram"));
  foreach(var f in files){
   var path=Local(stage,f.Key);long bytes=0;
   using(var source=f.Value.Open()) using(var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    var buf=new byte[65536];int n;
    while((n=source.Read(buf,0,buf.Length))>0){bytes+=n;if(bytes>f.Value.Length)throw new InvalidDataException("Файл больше ожидаемого.");target.Write(buf,0,n);}
   }
   if(bytes!=f.Value.Length)throw new InvalidDataException("Файл неполный.");
  }
 }
 [STAThread] static int Main(string[] args){
  bool verify=args.Length==1&&args[0]=="--verify-only";
  string stage=null;
  try{
   if(!verify){
    using(var user=WindowsIdentity.GetCurrent())
     if(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
      throw new InvalidOperationException("Открой скачанный EXE обычным двойным щелчком. Если панели понадобятся права администратора, она запросит их сама.");
   }
   if(!Environment.Is64BitOperatingSystem||Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")!="AMD64")
    throw new InvalidOperationException("Этот файл предназначен для Windows x64.");
   var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   if(!verify&&String.IsNullOrEmpty(local))throw new IOException("Не найдена папка приложения для текущего пользователя.");
   var appRoot=Path.Combine(local,"ZapretPanel");
   var versions=verify?Path.GetTempPath():Path.Combine(appRoot,"Versions");
   if(!verify){CheckDirectory(local);CheckDirectory(appRoot);CheckDirectory(versions);Directory.CreateDirectory(versions);}
   string install=Path.Combine(versions,Version+"-single-"+BundleHash.Substring(0,8));
   using(var bundle=Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleName)){
    if(bundle==null||Hash(bundle)!=BundleHash)throw new InvalidDataException("Контрольная сумма встроенного архива не совпала. Скачай EXE заново.");
    bundle.Position=0;
    using(var zip=new ZipArchive(bundle,ZipArchiveMode.Read)){
     var files=GetEntries(zip);
     if(!verify&&Directory.Exists(install)){
      if(!Matches(install,files))throw new IOException("Сохранённая копия этой сборки повреждена. Используй ZIP из релиза для чистого запуска.");
     }else{
      stage=Path.Combine(versions,"ZapretPanel-stage-"+Guid.NewGuid().ToString("N"));
      WriteFiles(stage,files);
      if(!Matches(stage,files))throw new InvalidDataException("Контрольная проверка распакованных файлов не прошла.");
      var ver=FileVersionInfo.GetVersionInfo(Local(stage,"ZapretPanel.exe"));
      if(ver.ProductName!="Zapret Panel"||ver.FileVersion!=Version+".0")
       throw new InvalidDataException("Версия панели не совпала.");
      if(verify){
       using(var test=Process.Start(new ProcessStartInfo(Local(stage,"ZapretPanel.exe"),"--self-test"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=stage})){
        if(test==null||!test.WaitForExit(35000)||test.ExitCode!=0)throw new IOException("Проверка панели не прошла.");
       }
       return 0;
      }
      try{Directory.Move(stage,install);stage=null;}
      catch(IOException){if(!Matches(install,files))throw;}
     }
    }
   }
   var exe=Local(install,"ZapretPanel.exe");
   using(var p=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=install})){
    if(p==null)throw new IOException("Не удалось открыть панель.");
   }
   return 0;
  }catch(Exception e){
   if(!verify)MessageBox.Show(e.Message,"Zapret Panel",MessageBoxButtons.OK,MessageBoxIcon.Warning);
   return 1;
  }finally{if(stage!=null)Clean(stage);}
 }
}