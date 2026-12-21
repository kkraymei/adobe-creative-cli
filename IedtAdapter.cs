using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;

partial class Adobe {
 const string IedtHelp=@"
Sony Imaging Edge Edit
 adobe iedt status | inspect IMAGE | read ARW|JPEG [--set key=value]...
 adobe iedt preset ARW OUT.xml [--set key=value]... [--apply]
 adobe iedt export ARW|JPEG OUT.jpg|OUT.tif [--preset FILE] [--set key=value]... [--apply]
 adobe iedt batch SRC OUT [--input jpeg] --format jpg|tif|xml [--preset FILE] [--set key=value]... [--resume] [--apply]
 adobe iedt apply PLAN.json [--apply]   preview, or with --apply run a plan from export|preset|batch ... --plan PLAN.json once it is approved
 adobe iedt rollback PLAN.json [--apply]   preview, or with --apply move the files the plan created to the Recycle Bin
 Non-interactive --apply on export, preset and batch needs an approved plan (IEDT_DIRECT_APPLY=1 overrides).
 read opens Edit on a temporary copy. Export and batch return outputs for Flow steps.
 JPEG to JPG: radius, center, periphery, curve-y/r/g/b, rotate, tilt (tenths), crop-width and crop-height. ARW export/batch jpg|tif also accept rotate, tilt and crop (not XML). JPEG read also accepts display-highlights/shadows/gamut.
 RAW settings: look, exposure, wb, dro, contrast, whites, blacks, highlights, shadows, fade, hue, saturation, tint, sharpness, clarity, fineness, radius, center, periphery, distortion, ca, nr, nr-gain, nr-edge, nr-chroma, curve-y/r/g/b. See IEDT README for ranges.";
 static object Iedt(string app,string[] av){
  Need(av.Length>0&&new[]{"status","read","inspect","export","preset","batch","apply","rollback"}.Contains(av[0])&&!av.Contains("--flow"),IedtHelp);
  string exe=Environment.GetEnvironmentVariable("IEDT_EXE")??Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\IEDT\iedt.exe"));
  Need(File.Exists(exe),"Set IEDT_EXE to iedt.exe");
  var info=new ProcessStartInfo(exe,String.Join(" ",av.Select(Quote))){
   UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
   StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,CreateNoWindow=true};
  using(var child=Process.Start(info)){
   var stdout=child.StandardOutput.ReadToEndAsync();
   var stderr=child.StandardError.ReadToEndAsync();
   int timeout=3600000;
   string custom;int ms;
   if((custom=Environment.GetEnvironmentVariable("IEDT_TIMEOUT_MS"))!=null&&int.TryParse(custom,out ms)&&ms>=60000&&ms<=86400000)timeout=ms;
   if(!child.WaitForExit(timeout)){try{if(!child.HasExited)child.Kill();}catch{}throw new TimeoutException("IEDT still running. Check Edit and the batch journal before retrying.");}
   string data=stdout.Result.Trim();
   if(child.ExitCode!=0){
    string message=data.Length>0?data:stderr.Result.Trim();
    try{var detail=Json.Parse(data) as System.Collections.Generic.Dictionary<string,object>;if(detail!=null&&detail.ContainsKey("error"))message=Field(detail,"error");}catch(FormatException){}
    Need(false,message.Length>0?message:"IEDT exited with code "+child.ExitCode);
   }
   return Json.Parse(data);
  }
 }
}


