using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

// Deliberately limited local-media backend. Never parses or edits a .prproj,
// executes user-supplied filters, or falls back from a native Premiere command.
partial class Adobe {
    const string PrLocalVersion="pr-ffmpeg-2";
    const int PrAudioRate=48000;
    const string PrMediaFormats="mov,wav,flac,mp3";
    static bool PrLocalWrite(string op){return op=="roughcut"||op=="mix-audio"||op=="deliver";}
    static bool PrLocalCommand(string op){return PrLocalWrite(op)||op=="capabilities"||op=="verify-export";}
    static string PrTool(string name){
        string leaf=Path.DirectorySeparatorChar=='\\'?name+".exe":name;
        foreach(string folder in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)){
            string full=folder.Trim().Trim('"');
            if(full==""||!Path.IsPathRooted(full))continue;
            try{string path=Path.Combine(full,leaf);if(File.Exists(path))return path;}catch(ArgumentException){}
        }
        return null;
    }
    static string PrBackend(string requested,string op){
        Need(requested==null||requested=="auto"||requested=="native"||requested=="ffmpeg","Premiere --backend must be native, ffmpeg or auto.");
        string actual=PrLocalCommand(op)?"ffmpeg":"native";
        Need(requested==null||requested=="auto"||requested==actual,"Backend "+requested+" does not support pr "+op+"; required: "+actual+". No fallback.");
        return actual;
    }
    static object PrCapabilities(){
        return new Map{
            {"schemaVersion",1},{"ruleVersion",PrLocalVersion},{"native",new {
                requiresHost=true,backend="cep",fallback=false,
                commands=CommandMap.Keys.Where(k=>k.StartsWith("pr.")&&!PrLocalCommand(k.Substring(3))).Select(k=>k.Substring(3)).OrderBy(s=>s).ToArray()}},
            {"ffmpeg",new {requiresHost=false,ffmpegAvailable=PrTool("ffmpeg")!=null,ffprobeAvailable=PrTool("ffprobe")!=null,commands=new[]{"roughcut","mix-audio","deliver","verify-export"},inputs=new[]{".mp4",".mov",".m4v",".m4a",".wav",".flac",".mp3"},nativeProjectEditing=false}},
            {"auto","Fixed by command; never substitutes FFmpeg for Adobe-native editing/rendering."}};
    }
    static string PrN(double n){return n.ToString("0.#########",CultureInfo.InvariantCulture);}
    static double PrNumber(object v,string label,double min,double max){
        Need(v!=null&&!(v is string)&&!(v is bool)&&!(v is IDictionary)&&!(v is IList),"Expected numeric "+label);
        double n;Need(Double.TryParse(Convert.ToString(v,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&!Double.IsNaN(n)&&!Double.IsInfinity(n)&&n>=min&&n<=max,"Invalid "+label);
        return n;
    }
    static double PrNumeric(Map spec,string name,double min,double max,double? fallback=null){
        if(!spec.ContainsKey(name)){Need(fallback.HasValue,"Missing "+name);return fallback.Value;}
        return PrNumber(spec[name],name,min,max);
    }
    static double PrProbeNumber(Map row,string key){
        double d;return Double.TryParse(Field(row,key),NumberStyles.Float,CultureInfo.InvariantCulture,out d)&&!Double.IsNaN(d)&&!Double.IsInfinity(d)?d:0;
    }
    static void PrFields(Map o,string[] required,params string[] optional){
        Need(o!=null,"Expected JSON object");
        foreach(string key in required)Need(o.ContainsKey(key),"Missing "+key);
        foreach(string key in o.Keys)Need(required.Contains(key)||optional.Contains(key),"Unsupported spec property: "+key);
    }
    static string PrString(Map o,string key){
        var s=Json.Get(o,key) as string;Need(!String.IsNullOrWhiteSpace(s),"Missing text "+key);return s;
    }
    static string PrPath(string file,string baseDirectory){
        Need(!String.IsNullOrWhiteSpace(file)&&file.IndexOfAny(new[]{'\0','\r','\n'})<0,"Invalid path");
        string path=Path.GetFullPath(Path.IsPathRooted(file)?file:Path.Combine(baseDirectory,file));
        Need(!path.StartsWith("\\\\")&&!path.StartsWith("//"),"Only local files are supported");
        int colon=path.IndexOf(':');Need(colon<0||Path.DirectorySeparatorChar=='\\'&&colon==1&&path.IndexOf(':',2)<0,"File URL, device or alternate data stream not allowed");
        string[] components=path.Substring(Path.GetPathRoot(path).Length).Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        foreach(string part in components){
            string stem=part.Split('.')[0].TrimEnd(' ');
            Need(part!=""&&!part.EndsWith(" ")&&!part.EndsWith(".")&&!Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",RegexOptions.IgnoreCase),"Invalid path component");
        }
        // Do not traverse an existing symlink, junction or reparse-point input/output parent.
        for(string p=path;!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            if(File.Exists(p)||Directory.Exists(p))Need((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"Reparse point not supported: "+p);
            if(p==Path.GetPathRoot(p))break;
        }
        if(Path.DirectorySeparatorChar=='\\')Need(new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Network,"Network-backed drive not supported.");
        return path;
    }
    static string PrSha(Stream s){
        s.Position=0;string value=StreamSha(s);s.Position=0;return value;
    }
    static string PrHashString(string text){using(var ms=new MemoryStream(Encoding.UTF8.GetBytes(text)))return PrSha(ms);}
    sealed class PrProcessResult { public string Out,Err; }
    static PrProcessResult PrRun(string exe,IEnumerable<string> args,int timeout=900000){
        Need(exe!=null,"FFmpeg/ffprobe must already be available on PATH");
        string arguments=String.Join(" ",args.Select(Quote));
        Need(arguments.Length<=25000,"Command too long; use fewer or shorter-path clips.");
        var psi=new ProcessStartInfo(exe,arguments){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        using(var process=Process.Start(psi)){
            var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(timeout)){
                try{process.Kill();process.WaitForExit(5000);}catch(InvalidOperationException){}
                throw new TimeoutException("FFmpeg/ffprobe timed out; no output published.");
            }
            string result=output.Result,detail=error.Result;
            if(process.ExitCode!=0)throw new InvalidOperationException(Path.GetFileName(exe)+" exit "+process.ExitCode+": "+detail.Substring(Math.Max(0,detail.Length-3000)));
            return new PrProcessResult{Out=result,Err=detail};
        }
    }
    static string PrToolVersion(string exe){
        string text=PrRun(exe,new[]{"-version"},10000).Out;
        string line=text.Split('\n')[0].Trim();Need(line.Length>0&&line.Length<1024,"Cannot identify FFmpeg tool version.");return line;
    }
    static List<string> PrFfArgs(string log="error"){return new List<string>{"-hide_banner","-nostdin","-v",log,"-xerror","-n","-filter_complex_threads","1"};}
    static void PrInput(List<string> args,string file,double? start=null,double? duration=null){
        args.AddRange(new[]{"-protocol_whitelist","file","-format_whitelist",PrMediaFormats});
        if(start.HasValue&&start.Value>0)args.AddRange(new[]{"-ss",PrN(start.Value)});
        if(duration.HasValue)args.AddRange(new[]{"-t",PrN(duration.Value)});
        args.AddRange(new[]{"-i",file});
    }
    static Map PrMediaProbe(string probe,string path){
        return Json.Parse(PrRun(probe,new[]{"-v","error","-protocol_whitelist","file","-format_whitelist",PrMediaFormats,
            "-show_entries","format=duration,format_name,start_time:format_tags=major_brand:stream=index,codec_name,codec_type,width,height,pix_fmt,r_frame_rate,avg_frame_rate,duration,duration_ts,time_base,start_pts,start_time,nb_frames,sample_rate,channels,profile",
            "-of","json","-i",path},30000).Out);
    }
    static Map[] PrStreams(Map media,string type){
        return (Json.Get(media,"streams") as IList??new object[0]).Cast<object>().OfType<Map>().Where(m=>Field(m,"codec_type")==type).ToArray();
    }
    static bool PrTimeBase(Map stream,out decimal tick){
        tick=0;string[] r=Field(stream,"time_base").Split('/');long n,d;
        if(r.Length!=2||!Int64.TryParse(r[0],NumberStyles.None,CultureInfo.InvariantCulture,out n)||!Int64.TryParse(r[1],NumberStyles.None,CultureInfo.InvariantCulture,out d)||n<=0||d<=0||n>Int32.MaxValue||d>Int32.MaxValue)return false;
        tick=(decimal)n/d;return true;
    }
    static bool PrDurationTicks(Map stream,out decimal seconds){
        seconds=0;decimal tick;long ts;
        if(!PrTimeBase(stream,out tick)||!Int64.TryParse(Field(stream,"duration_ts"),NumberStyles.None,CultureInfo.InvariantCulture,out ts)||ts<=0)return false;
        seconds=ts*tick;return seconds>0;
    }
    static double PrDuration(Map media,Map stream){
        decimal precise;double d=PrDurationTicks(stream,out precise)?(double)precise:PrProbeNumber(stream,"duration");
        if(d<=0)d=PrProbeNumber((Json.Get(media,"format") as Map)??new Map(),"duration");
        Need(d>0&&d<=3600,"Media must have a probeable duration in (0,3600] seconds");return d;
    }
    static long PrSampleCount(double seconds){return checked((long)Math.Round(seconds*PrAudioRate,MidpointRounding.AwayFromZero));}
    static long PrSamples(Map stream,string label){
        // Our fixed-rate PCM and AAC muxes use 1/48000; don't infer a count from rounded duration strings.
        long samples=0;
        Need(Field(stream,"time_base")=="1/48000"&&Field(stream,"sample_rate")=="48000"&&Int64.TryParse(Field(stream,"duration_ts"),NumberStyles.None,CultureInfo.InvariantCulture,out samples)&&samples>0,label+": no exact 48 kHz duration sample count");
        return samples;
    }
    sealed class PrSource:IDisposable{
        public string Path,Hash;public FileStream Stream;public Map Probe;
        public void Dispose(){if(Stream!=null)Stream.Dispose();}
    }
    sealed class PrClip{
        public PrSource Source;public double Start,Duration,At,Gain;public int Frames;
        public Map Row(){return new Map{{"file",Source.Path},{"in",Start},{"duration",Duration},{"at",At},{"gainDb",Gain},{"frames",Frames}};}
    }
    sealed class PrLocalPlan:IDisposable{
        public string Op,Output,PlanId,FFmpeg,FFprobe,Spec,SpecHash,FfVersion,ProbeVersion;
        public FileStream SpecStream;
        public Dictionary<string,PrSource> Sources=new Dictionary<string,PrSource>(Path.DirectorySeparatorChar=='\\'?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        public List<PrClip> Clips=new List<PrClip>();public PrSource Video;
        public double Seconds,Target=-16,Peak=-1;public int Width=640,Height=360,Fps=30,Frames;public long AudioSamples;
        public PrSource Load(string text){
            string f=PrPath(text,Path.GetDirectoryName(Spec));PrSource source;
            if(Sources.TryGetValue(f,out source))return source;
            Need(File.Exists(f)&&new[]{".mp4",".mov",".m4v",".m4a",".wav",".flac",".mp3"}.Contains(Path.GetExtension(f).ToLowerInvariant()),"Unsupported or missing media: "+f);
            source=new PrSource{Path=f};Sources.Add(f,source);
            source.Stream=new FileStream(f,FileMode.Open,FileAccess.Read,FileShare.Read);
            Need(source.Stream.Length>0,"Empty media: "+f);
            source.Hash=PrSha(source.Stream);source.Probe=PrMediaProbe(FFprobe,f);return source;
        }
        public Map[] Inputs(){return Sources.Values.OrderBy(s=>s.Path,StringComparer.Ordinal).Select(s=>new Map{{"path",s.Path},{"bytes",s.Stream.Length},{"sha256",s.Hash}}).ToArray();}
        public void Confirm(){
            // Also re-open each named file to catch replacements on platforms where share locks are advisory.
            using(var current=File.OpenRead(PrPath(Spec,Environment.CurrentDirectory)))
                Need(SpecHash==PrSha(SpecStream)&&SpecHash==PrSha(current),"Spec changed during processing; no output published.");
            foreach(var i in Sources.Values)using(var current=File.OpenRead(PrPath(i.Path,Environment.CurrentDirectory)))
                Need(i.Hash==PrSha(i.Stream)&&i.Hash==PrSha(current),"Media changed during processing; no output published: "+i.Path);
            Need(FfVersion==PrToolVersion(FFmpeg)&&ProbeVersion==PrToolVersion(FFprobe),"FFmpeg tool version changed; no output published.");
        }
        public void Dispose(){foreach(var s in Sources.Values)s.Dispose();if(SpecStream!=null)SpecStream.Dispose();}
        public Map Describe(bool preview){
            return new Map{{"preview",preview},{"operation","pr "+Op},{"backend","ffmpeg"},{"requiresHost",false},{"ruleVersion",PrLocalVersion},
                {"planId",PlanId},{"spec",Spec},{"specSha256",SpecHash},{"inputs",Inputs()},{"output",Output},{"outputs",new[]{Output}},
                {"tools",new[]{new {path=FFmpeg,version=FfVersion},new {path=FFprobe,version=ProbeVersion}}},
                {"seconds",Seconds},{"audioTargetSamples",Op=="roughcut"?null:(object)AudioSamples},{"audioTargetSeconds",Op=="roughcut"?null:(object)((double)AudioSamples/PrAudioRate)},{"clips",Clips.Select(c=>c.Row()).ToArray()},{"video",Video==null?null:Video.Path},
                {"width",Op=="roughcut"?(object)Width:null},{"height",Op=="roughcut"?(object)Height:null},{"fps",Op=="roughcut"?(object)Fps:null},
                {"frames",Op=="roughcut"?(object)Frames:null},{"targetLufs",Op=="roughcut"?null:(object)Target},{"peakDbtp",Op=="roughcut"?null:(object)Peak}};
        }
    }
    static PrLocalPlan PrPlan(string op,string spec,string output){
        var p=new PrLocalPlan{Op=op,FFmpeg=PrTool("ffmpeg"),FFprobe=PrTool("ffprobe")};
        try{
            Need(p.FFmpeg!=null&&p.FFprobe!=null,"FFmpeg and ffprobe must already be on PATH. No Adobe host is used.");
            p.FfVersion=PrToolVersion(p.FFmpeg);p.ProbeVersion=PrToolVersion(p.FFprobe);
            p.Spec=PrPath(spec,Environment.CurrentDirectory);p.Output=PrPath(output,Environment.CurrentDirectory);
            Need(Path.GetExtension(p.Spec).Equals(".json",StringComparison.OrdinalIgnoreCase)&&File.Exists(p.Spec),"Expected local JSON spec");
            Need(Path.GetExtension(p.Output).Equals(op=="mix-audio"?".m4a":".mp4",StringComparison.OrdinalIgnoreCase),"Wrong output extension");
            Need(Directory.Exists(Path.GetDirectoryName(p.Output))&&!File.Exists(p.Output)&&!Directory.Exists(p.Output),"Output already exists or parent is missing");
            p.SpecStream=new FileStream(p.Spec,FileMode.Open,FileAccess.Read,FileShare.Read);
            Need(p.SpecStream.Length>0&&p.SpecStream.Length<=262144,"Spec must be 1-262144 bytes");
            p.SpecHash=PrSha(p.SpecStream);
            Map root;using(var reader=new StreamReader(p.SpecStream,new UTF8Encoding(false,true),true,4096,true))root=Json.Parse(reader.ReadToEnd());
            if(op=="roughcut")PrFields(root,new[]{"version","clips"},"width","height","fps");
            else if(op=="mix-audio")PrFields(root,new[]{"version","duration","tracks"},"targetLufs","peakDbtp");
            else PrFields(root,new[]{"version","video","tracks"},"targetLufs","peakDbtp");
            Need(PrNumeric(root,"version",1,1)==1,"Unsupported spec version");
            if(op=="roughcut"){
                double w=PrNumeric(root,"width",320,960,640),h=PrNumeric(root,"height",180,540,360),f=PrNumeric(root,"fps",24,30,30);
                Need(w%2==0&&h%2==0&&new[]{24.0,25.0,30.0}.Contains(f),"Width/height must be even; fps 24, 25 or 30.");
                p.Width=(int)w;p.Height=(int)h;p.Fps=(int)f;
            }else{
                p.Target=PrNumeric(root,"targetLufs",-24,-12,-16);p.Peak=PrNumeric(root,"peakDbtp",-6,-1,-1);
                if(op=="deliver"){
                    p.Video=p.Load(PrString(root,"video"));var v=PrStreams(p.Video.Probe,"video");
                    Need(v.Length==1&&Field(v[0],"codec_name")=="h264"&&PrProbeNumber(v[0],"width")>0&&PrProbeNumber(v[0],"height")>0,"Delivery requires one already-rendered H.264 video stream; it never re-encodes video.");
                    p.Seconds=PrDuration(p.Video.Probe,v[0]);
                }else p.Seconds=PrNumeric(root,"duration",0.4,3600);
                Need(p.Seconds>=0.4,"Mix must be at least 0.4 seconds for a loudness check.");p.AudioSamples=PrSampleCount(p.Seconds);
            }
            IList clips=Json.Get(root,op=="roughcut"?"clips":"tracks") as IList;
            Need(clips!=null&&clips.Count>=1&&clips.Count<=16,"Spec requires 1-16 clips/tracks.");
            foreach(object obj in clips){
                Map c=obj as Map;
                if(op=="roughcut")PrFields(c,new[]{"file","in","duration"},"gainDb");
                else PrFields(c,new[]{"file","in","duration","at"},"gainDb");
                var clip=new PrClip{Source=p.Load(PrString(c,"file")),Start=PrNumeric(c,"in",0,3600),Duration=PrNumeric(c,"duration",0.001,3600),Gain=PrNumeric(c,"gainDb",-60,12,0)};
                var stream=PrStreams(clip.Source.Probe,op=="roughcut"?"video":"audio");
                Need(stream.Length>=1,"Required media stream missing: "+clip.Source.Path);
                if(op=="roughcut"){
                    clip.Frames=(int)Math.Round(clip.Duration*p.Fps,MidpointRounding.AwayFromZero);
                    Need(clip.Frames>=1,"Cut shorter than one output frame");
                    clip.Duration=(double)clip.Frames/p.Fps;clip.At=(double)p.Frames/p.Fps;p.Frames+=clip.Frames;p.Seconds=(double)p.Frames/p.Fps;
                    Need(p.Seconds<=600,"Roughcut preview limited to 600 seconds.");
                }else{
                    clip.At=PrNumeric(c,"at",0,p.Seconds);
                    Need(Math.Abs(clip.At*1000-Math.Round(clip.At*1000))<0.000001,"Track start must use whole milliseconds.");
                    Need(clip.At+clip.Duration<=p.Seconds+0.001,"Track extends beyond requested output duration.");
                }
                Need(clip.Start+clip.Duration<=PrDuration(clip.Source.Probe,stream[0])+0.001,"Cut/track extends beyond source duration: "+clip.Source.Path);
                p.Clips.Add(clip);
            }
            p.PlanId=PrHashString(Json.Encode(new Map{{"rule",PrLocalVersion},{"op",p.Op},{"spec",p.Spec},{"specSha256",p.SpecHash},{"output",p.Output},{"inputs",p.Inputs()},{"tools",new[]{p.FFmpeg,p.FfVersion,p.FFprobe,p.ProbeVersion}}}));
            return p;
        }catch{p.Dispose();throw;}
    }
    static string PrAudio(string input,double duration,double gain){
        return input+"atrim=duration="+PrN(duration)+",asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,volume="+PrN(gain)+"dB,apad,atrim=duration="+PrN(duration);
    }
    static void PrRoughcut(PrLocalPlan p,string output){
        var args=PrFfArgs();var graph=new List<string>();var labels=new StringBuilder();
        for(int i=0;i<p.Clips.Count;i++){
            var c=p.Clips[i];PrInput(args,c.Source.Path,c.Start,c.Duration);
            graph.Add("["+i+":v:0]setpts=PTS-STARTPTS,fps="+p.Fps+",scale="+p.Width+":"+p.Height+":force_original_aspect_ratio=decrease,pad="+p.Width+":"+p.Height+":(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p,tpad=stop_mode=clone:stop_duration="+PrN(1.0/p.Fps)+",trim=end_frame="+c.Frames+",setpts=PTS-STARTPTS[v"+i+"]");
            graph.Add((PrStreams(c.Source.Probe,"audio").Length==0?"anullsrc=r=48000:cl=stereo,atrim=duration="+PrN(c.Duration):PrAudio("["+i+":a:0]",c.Duration,c.Gain))+"[a"+i+"]");
            labels.Append("[v"+i+"][a"+i+"]");
        }
        graph.Add(labels+"concat=n="+p.Clips.Count+":v=1:a=1[v][a]");
        args.AddRange(new[]{"-filter_complex",String.Join(";",graph),"-map","[v]","-map","[a]","-c:v","libx264","-preset","fast","-crf","23","-pix_fmt","yuv420p","-c:a","aac","-b:a","192k","-ar","48000","-ac","2","-map_metadata","-1","-map_chapters","-1","-movflags","+faststart","-f","mp4",output});
        PrRun(p.FFmpeg,args);
    }
    static long PrPcmLength(PrLocalPlan p,string file,string label){
        Map[] streams=PrStreams(PrMediaProbe(p.FFprobe,file),"audio");
        Need(streams.Length==1&&Field(streams[0],"codec_name")=="pcm_f32le"&&Field(streams[0],"channels")=="2",label+": expected stereo float PCM");
        long count=PrSamples(streams[0],label);
        Need(count==p.AudioSamples,label+": exact sample count mismatch ("+count+" vs "+p.AudioSamples+"); no output published.");
        return count;
    }
    static Map PrMix(PrLocalPlan p,string mixed,string normalized,string aac){
        var args=PrFfArgs();var graph=new List<string>();var labels=new StringBuilder();
        string sampleLimit=p.AudioSamples.ToString(CultureInfo.InvariantCulture);
        for(int i=0;i<p.Clips.Count;i++){
            var c=p.Clips[i];PrInput(args,c.Source.Path,c.Start,c.Duration);
            graph.Add(PrAudio("["+i+":a:0]",c.Duration,c.Gain)+",adelay="+PrN(c.At*1000)+":all=1,apad,atrim=end_sample="+sampleLimit+"[a"+i+"]");labels.Append("[a"+i+"]");
        }
        graph.Add(labels+"amix=inputs="+p.Clips.Count+":normalize=0:dropout_transition=0,atrim=end_sample="+sampleLimit+"[mix]");
        args.AddRange(new[]{"-filter_complex",String.Join(";",graph),"-map","[mix]","-c:a","pcm_f32le","-f","wav",mixed});PrRun(p.FFmpeg,args);
        long mixedSamples=PrPcmLength(p,mixed,"Pre-normalization PCM");
        // Dynamic loudnorm may flush a tail at 192 kHz even when the source ends at the intended
        // sample. Bound the output AFTER 48 kHz resampling, without padding a short result.
        // Encode only the independently verified, exact-length normalized PCM.
        string filter="loudnorm=I="+PrN(p.Target)+":TP="+PrN(p.Peak-0.5)+":LRA=11";
        Map measurement=PrLoudness(p,mixed,filter);
        string[] keys={"input_i","input_tp","input_lra","input_thresh","target_offset"};
        var numbers=new List<double>();
        foreach(string k in keys){double n;Need(Double.TryParse(Field(measurement,k),NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&!Double.IsNaN(n)&&!Double.IsInfinity(n),"Loudness cannot be measured (silence or invalid material); no output published.");numbers.Add(n);}
        string norm=filter+":measured_I="+PrN(numbers[0])+":measured_TP="+PrN(numbers[1])+":measured_LRA="+PrN(numbers[2])+":measured_thresh="+PrN(numbers[3])+":offset="+PrN(numbers[4])+":linear=true:print_format=json";
        args=PrFfArgs("info");PrInput(args,mixed);
        args.AddRange(new[]{"-map","0:a:0","-af",norm+",aresample=48000,atrim=end_sample="+sampleLimit+",asetpts=N/SR/TB","-ar","48000","-ac","2","-c:a","pcm_f32le","-f","wav",normalized});
        Map pass2=PrLoudnessJson(PrRun(p.FFmpeg,args).Err);
        long normalizedSamples=PrPcmLength(p,normalized,"Post-normalization PCM");
        args=PrFfArgs();PrInput(args,normalized);args.AddRange(new[]{"-map","0:a:0","-ar","48000","-ac","2","-c:a","aac","-b:a","320k","-map_metadata","-1","-map_chapters","-1","-movflags","+faststart","-movie_timescale","48000","-f","ipod",aac});
        PrRun(p.FFmpeg,args);
        return new Map{{"inputLra",numbers[2]},{"normalizationType",Field(pass2,"normalization_type")},{"mixedSamples",mixedSamples},{"normalizedSamples",normalizedSamples}};
    }
    static Map PrLoudness(PrLocalPlan p,string file,string filter){
        var args=PrFfArgs("info");PrInput(args,file);args.AddRange(new[]{"-map","0:a:0","-af",filter+":print_format=json","-f","null","-"});
        return PrLoudnessJson(PrRun(p.FFmpeg,args).Err);
    }
    static Map PrLoudnessJson(string log){
        int start=log.LastIndexOf('{'),end=log.LastIndexOf('}');
        Need(start>=0&&end>start,"No FFmpeg loudness measurement");return Json.Parse(log.Substring(start,end-start+1));
    }
    static string PrVideoHash(PrLocalPlan p,string file){
        var a=PrFfArgs();PrInput(a,file);a.AddRange(new[]{"-map","0:v:0","-c:v","copy","-f","hash","-hash","sha256","-"});
        string v=PrRun(p.FFmpeg,a).Out.Trim();Need(Regex.IsMatch(v,@"^SHA256=[0-9a-fA-F]{64}$"),"No video packet hash");return v;
    }
    // Read top-level ISO BMFF box headers; +faststart must actually place moov before mdat.
    static bool PrFastStart(string path){
        using(var s=File.OpenRead(path)){
            bool moov=false,mdat=false;int boxes=0;
            while(s.Position<s.Length){
                long start=s.Position;byte[] h=new byte[8];if(s.Read(h,0,8)!=8||++boxes>10000)return false;
                ulong len=(ulong)h[0]<<24|(ulong)h[1]<<16|(ulong)h[2]<<8|h[3];
                string kind=Encoding.ASCII.GetString(h,4,4);int header=8;
                if(len==1){if(s.Read(h,0,8)!=8)return false;len=0;for(int i=0;i<8;i++)len=len<<8|h[i];header=16;}
                if(len==0)len=(ulong)(s.Length-start);
                if(len<(ulong)header||len>(ulong)(s.Length-start))return false;
                if(kind=="moov"){if(mdat||moov)return false;moov=true;}
                if(kind=="mdat"){if(!moov)return false;mdat=true;}
                s.Position=start+(long)len;
            }
            return moov&&mdat;
        }
    }
    static Map PrAudioTimeline(PrLocalPlan p,string output,Map stream){
        long presented=PrSamples(stream,"Final AAC");
        Need(presented==p.AudioSamples&&Field(stream,"start_pts")=="0",
            "Audio presentation sample mismatch: expected "+p.AudioSamples+" at sample 0, got "+presented+" at "+Field(stream,"start_pts")+"; no output published.");
        // Independently decode the audio frame timeline. On decoders that expose the final
        // AAC frame padding, only a shortened presentation duration on THAT final frame is
        // allowed: no real missing samples, internal gaps/overlaps or arbitrary extra tail.
        var probeArgs=new[]{"-v","error","-protocol_whitelist","file","-format_whitelist",PrMediaFormats,"-select_streams","a:0",
            "-show_frames","-show_entries","frame=pts,duration,pkt_duration,nb_samples","-of","compact=p=0:nk=0","-i",output};
        var lines=PrRun(p.FFprobe,probeArgs).Out.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        Need(lines.Length>0&&lines.Length<=200000,"Missing/oversized decoded audio frame timeline");
        long decoded=0,presentation=0,padding=0;
        for(int i=0;i<lines.Length;i++){
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string entry in lines[i].Split('|')){
                int at=entry.IndexOf('=');if(at>0)fields[entry.Substring(0,at)]=entry.Substring(at+1);
            }
            long pts=0,n=0,d=0;string text;
            Need(fields.TryGetValue("pts",out text)&&Int64.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out pts)&&pts==decoded,
                "Decoded audio timestamps discontinuous or unavailable at frame "+i);
            Need(fields.TryGetValue("nb_samples",out text)&&Int64.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n>=1&&n<=1024,
                "Invalid decoded AAC frame sample count");
            if(!(fields.TryGetValue("duration",out text)||fields.TryGetValue("pkt_duration",out text))||!Int64.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out d))d=n;
            Need(d>=1&&d<=n&&(i==lines.Length-1||d==n),"Unexpected AAC presentation padding before the final frame");
            decoded+=n;presentation+=d;padding+=n-d;
        }
        Need(presentation==p.AudioSamples&&decoded==presentation+padding&&padding<=1023,
            "Decoded AAC timeline mismatch: expected "+p.AudioSamples+", presented "+presentation+", decoded "+decoded+"; no output published.");
        return new Map{{"targetSamples",p.AudioSamples},{"presentationSamples",presentation},{"decodedSamples",decoded},{"decoderTailPaddingSamples",padding},{"startSample",0},{"sampleRate",PrAudioRate},{"durationSeconds",(double)presentation/PrAudioRate}};
    }
    static Map PrVerifyLocal(PrLocalPlan p,string output){
        Map meta=PrMediaProbe(p.FFprobe,output);var audio=PrStreams(meta,"audio");var video=PrStreams(meta,"video");bool rough=p.Op=="roughcut",hasVideo=p.Op!="mix-audio";
        Need(audio.Length==1&&Field(audio[0],"codec_name")=="aac"&&PrProbeNumber(audio[0],"sample_rate")==48000&&PrProbeNumber(audio[0],"channels")==2,"Expected AAC 48kHz stereo output");
        Need(video.Length==(hasVideo?1:0),"Unexpected output video stream count");
        var format=Json.Get(meta,"format") as Map;var tags=Json.Get(format??new Map(),"tags") as Map;
        string brand=tags==null?"":Field(tags,"major_brand").Trim();
        Need(new[]{"isom","iso2","mp41","mp42","M4A","avc1"}.Contains(brand),"Unexpected MP4/M4A container brand: "+brand);
        Need(PrFastStart(output),"MP4/M4A faststart boxes failed validation.");
        double aSeconds=PrDuration(meta,audio[0]);double tolerance=rough?Math.Max(0.05,1.5/p.Fps):0.06;
        // Roughcut is a different preview timeline; mix/deliver require exact presentation samples.
        Map audioTimeline=null;
        if(rough)Need(Math.Abs(aSeconds-p.Seconds)<=tolerance,"Audio duration mismatch; no output published.");
        else audioTimeline=PrAudioTimeline(p,output,audio[0]);
        string packetHash=null;
        if(hasVideo){
            Need(Field(video[0],"codec_name")=="h264","Expected H.264 video");
            Need(Math.Abs(PrDuration(meta,video[0])-p.Seconds)<=tolerance,"Video duration mismatch; no output published.");
            if(rough)Need(PrProbeNumber(video[0],"width")==p.Width&&PrProbeNumber(video[0],"height")==p.Height&&PrProbeNumber(video[0],"nb_frames")==p.Frames&&Field(video[0],"pix_fmt")=="yuv420p","Roughcut frame count, pixel format or size mismatch");
            else{
                packetHash=PrVideoHash(p,output);
                Need(packetHash==PrVideoHash(p,p.Video.Path),"Remux video packet hash differs; no output published.");
                var source=PrStreams(p.Video.Probe,"video")[0];decimal before,after,t1,t2;
                if(PrDurationTicks(source,out before)&&PrDurationTicks(video[0],out after)&&PrTimeBase(source,out t1)&&PrTimeBase(video[0],out t2))
                    Need(Math.Abs(before-after)<=Math.Max(t1,t2),"Remux changed exact video presentation duration; no output published.");
            }
        }
        var a=PrFfArgs();PrInput(a,output);a.AddRange(new[]{"-map","0:v:0?","-map","0:a:0","-f","null","-"});PrRun(p.FFmpeg,a);
        Map levels=null;
        if(!rough){
            levels=PrLoudness(p,output,"loudnorm=I="+PrN(p.Target)+":TP="+PrN(p.Peak)+":LRA=11");
            double lufs,tp;Need(Double.TryParse(Field(levels,"input_i"),NumberStyles.Float,CultureInfo.InvariantCulture,out lufs)&&!Double.IsInfinity(lufs)&&Math.Abs(lufs-p.Target)<=1.5,"Measured delivered loudness is outside target ±1.5 LU.");
            Need(Double.TryParse(Field(levels,"input_tp"),NumberStyles.Float,CultureInfo.InvariantCulture,out tp)&&!Double.IsNaN(tp)&&tp<=p.Peak,"Measured AAC true peak exceeds requested ceiling.");
            levels=new Map{{"integratedLufs",lufs},{"truePeakDbtp",tp}};
        }
        return new Map{{"fullDecode",true},{"fastStart",true},{"streamMetadata",meta},{"audioSeconds",aSeconds},{"audioTimeline",audioTimeline},{"videoPacketHash",packetHash},{"loudness",levels},{"visualQuality","not assessed"}};
    }
    static Map PrLocalRender(string op,string[] argv){
        var args=argv.ToList();bool apply=args.Remove("--apply");
        string expected=TakeOption(args,"--expect-plan","--expect-plan needs the preview planId");
        Need(args.Count==2&&!args.Any(s=>s.StartsWith("--")),"pr "+op+" SPEC.json OUTPUT [--expect-plan SHA256] [--apply]");
        Need(expected==null||Regex.IsMatch(expected,@"^[0-9a-f]{64}$"),"Invalid planId");
        using(var p=PrPlan(op,args[0],args[1])){
            Need(expected==null||expected==p.PlanId,"Input/spec/output fingerprint no longer matches the preview.");
            if(!apply)return p.Describe(true);
            string stage=Path.Combine(Path.GetDirectoryName(p.Output),".prlocal-stage-"+Guid.NewGuid().ToString("N"));
            Need(!File.Exists(stage)&&!Directory.Exists(stage),"Could not allocate staging directory");Directory.CreateDirectory(stage);
            string final=Path.Combine(stage,"result"+Path.GetExtension(p.Output)),mixed=Path.Combine(stage,"mixed.wav"),normalized=Path.Combine(stage,"normalized.wav"),aac=Path.Combine(stage,"audio.m4a");
            try{
                Map mix=null;
                if(op=="roughcut")PrRoughcut(p,final);
                else{
                    mix=PrMix(p,mixed,normalized,op=="mix-audio"?final:aac);
                    if(op=="deliver"){
                        var a=PrFfArgs();PrInput(a,p.Video.Path);PrInput(a,aac);
                        a.AddRange(new[]{"-map","0:v:0","-map","1:a:0","-c","copy","-map_metadata","-1","-map_chapters","-1","-movflags","+faststart","-movie_timescale","48000","-f","mp4",final});PrRun(p.FFmpeg,a);
                    }
                }
                Map quality=PrVerifyLocal(p,final);if(mix!=null)quality["audioNormalization"]=mix;
                p.Confirm();
                // Recheck named destination; Sys.MoveNew uses an exclusive move on both platforms.
                Need(!File.Exists(p.Output)&&!Directory.Exists(p.Output),"Destination appeared; no output overwritten.");PrPath(p.Output,Environment.CurrentDirectory);
                var proof=new Map{{"path",p.Output},{"bytes",new FileInfo(final).Length},{"ok",true},{"check","full-decode-and-stream-metadata"}};
                using(var s=File.OpenRead(final))proof["sha256"]=PrSha(s);
                Map result=p.Describe(false);result.Remove("preview");result["verification"]=quality;result["completion"]=new Map{{"stage","verified"},{"evidence","full-decode-and-stream-checks"},{"verified",true},{"outputs",new[]{proof}}};
                Sys.MoveNew(final,p.Output);return result;
            }finally{
                // Only known generated files inside our unique staging directory; never recursively remove a directory.
                foreach(string f in new[]{final,mixed,normalized,aac})try{if(File.Exists(f))File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}
                try{Directory.Delete(stage);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
