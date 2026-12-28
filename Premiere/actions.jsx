function host(module,req) {
    var action=req.action,path=req.path,project=req.project,seq=req.seq,x=req.args||[];
    function str(x) {
        return '"'+String(x).replace(/\\/g,'\\\\').replace(/"/g,'\\"').replace(/[\x00-\x1f]/g,function(c){return '\\u'+('000'+c.charCodeAt(0).toString(16)).slice(-4);})+'"';
    }
    function json(x){
        if(x===null||typeof x==='undefined')return 'null';
        if(typeof x==='string')return str(x);
        if(typeof x!=='object')return String(x);
        var a=[],i;
        if(x instanceof Array){for(i=0;i<x.length;i++)a.push(json(x[i]));return '['+a.join(',')+']';}
        for(i in x)if(x.hasOwnProperty(i))a.push(str(i)+':'+json(x[i]));
        return '{'+a.join(',')+'}';
    }
    // AE 在整个请求期间抑制警告框，脚本错误照常抛出并以 JSON 返回。
    var aeQuiet=false;
    if(module==="ae")try{if(typeof app.beginSuppressDialogs==="function"){app.beginSuppressDialogs();aeQuiet=true;}}catch(e){aeQuiet=false;}
    try{
                function ensure(ok,why){if(!ok)throw Error(why);}
        function dest(v){ensure(v&&!File(v).exists,"Output already exists");return File(v);}
        var i,j,k,items=[],item;
        if(module==="au"){
            function av(o,k){try{return o[k];}catch(e){return undefined;}}
            function auDoc(d){
                if(!d)return null;
                var z={},v;
                v=av(d,"displayName");if(typeof v==="undefined"||v===null)v=av(d,"name");
                if(typeof v!=="undefined"&&v!==null)z.name=String(v);
                v=av(d,"fileName");if(typeof v!=="undefined"&&v!==null&&String(v)!=="")z.fileName=String(v);
                v=av(d,"path");if(typeof v!=="undefined"&&v!==null)z.path=String(v);
                v=av(d,"uuid");if(typeof v==="undefined"||v===null)v=av(d,"id");if(typeof v==="undefined"||v===null)v=av(d,"identifier");
                if(typeof v!=="undefined"&&v!==null)z.id=String(v);
                v=av(d,"dirty");if(typeof v==="boolean")z.dirty=v;
                var rate=av(d,"sampleRate");
                var fmt=av(d,"sampleFormat");
                if(fmt&&fmt.length>=3){rate=fmt[0];z.bitDepth=Number(fmt[1]);z.channels=Number(fmt[2]);}
                if(typeof rate==="number"&&isFinite(rate))z.sampleRate=rate;
                var dur=av(d,"duration");
                if(typeof dur==="number"&&isFinite(dur)){z.durationSamples=dur;if(typeof rate==="number"&&rate>0)z.durationSeconds=dur/rate;}
                v=av(d,"playheadPosition");if(typeof v==="number"&&isFinite(v))z.playheadPosition=v;
                return z;
            }
            function auDocs(){
                var ds=av(app,"documents"),out=[],i;if(!ds)return out;
                for(i=0;i<ds.length;i++)out.push(auDoc(ds[i]));return out;
            }
            function auOutcome(r,what){
                if(r===false)throw Error(what+" failed");
                if(r&&r.error){
                    var why=typeof r.error==="string"?r.error:"",k;
                    if(r&&typeof r==="object")for(k in r)if(k!=="error"&&r[k]===true)why=(why?why+", ":"")+k;
                    throw Error(what+" failed"+(why?": "+why:""));
                }
                return r;
            }
            function auActive(){var d=av(app,"activeDocument");ensure(d,"No active Audition document");return d;}
            if(action==="status"){
                var tr=av(app,"transport"),st={version:String(app.version),build:String(av(app,"buildNumber")||""),documents:auDocs(),active:auDoc(av(app,"activeDocument"))};
                if(tr){if(typeof av(tr,"isPlaying")==="boolean")st.playing=av(tr,"isPlaying");if(typeof av(tr,"isPaused")==="boolean")st.paused=av(tr,"isPaused");if(typeof av(tr,"isRecordEnabled")==="boolean")st.recordEnabled=av(tr,"isRecordEnabled");}
                return json(st);
            }
            if(action==="documents")return json({documents:auDocs()});
            if(action==="open"){
                var opened=[];ensure(x.length>0,"No input files");
                for(var oi=0;oi<x.length;oi++){
                    ensure(File(x[oi]).exists,"Missing input file: "+x[oi]);
                    auOutcome(app.openDocument(new DocumentOpenParameter(String(x[oi]))),"Open");opened.push(String(x[oi]));
                }
                return json({opened:opened,count:opened.length,active:auDoc(av(app,"activeDocument"))});
            }
            if(action==="save"){
                var sd=auActive(),sr=sd.saveDocument();auOutcome(sr,"Save");
                return json({saved:true,active:auDoc(av(app,"activeDocument"))});
            }
            if(action==="save-as"||action==="export"){
                dest(path);
                var ed=auActive(),fn=av(ed,action==="export"?"exportDocument":"saveAsDocument"),er;
                if(typeof fn==="function")er=ed[action==="export"?"exportDocument":"saveAsDocument"](String(path));
                else {fn=av(ed,"saveAs");ensure(typeof fn==="function","Document does not support "+action);er=ed.saveAs(String(path),true);}
                auOutcome(er,action);
                if(action==="export")return json({exported:true,output:String(path)});
                return json({saved:true,output:String(path),active:auDoc(av(app,"activeDocument"))});
            }
            if(action==="close"){
                var cd=auActive();
                ensure(av(cd,"dirty")===false,"Save changes before closing the document");
                auOutcome(cd.closeDocument(),"Close");
                return json({closed:true,documents:auDocs()});
            }
            if(action==="play"||action==="pause"||action==="stop"){
                var at=av(app,"transport");ensure(at&&typeof av(at,action)==="function","Transport unavailable");
                at[action]();var ts={requested:action};
                if(typeof av(at,"isPlaying")==="boolean")ts.playing=av(at,"isPlaying");
                if(typeof av(at,"isPaused")==="boolean")ts.paused=av(at,"isPaused");
                return json(ts);
            }
            throw Error("Unknown AU action: "+action);
        }
        if(module==="me"){
            var h=app.getEncoderHost();
            if(action==="status")return json({state:String(h.getBatchEncoderStatus()),running:h.isBatchRunning()});
            if(action==="formats")return json({formats:h.getFormatList()});
            if(action==="start"){
                ensure(x[0]==="all"&&!h.isBatchRunning(),"Specify all; check batch");
                h.runBatch();return json({requested:"start all",state:String(h.getBatchEncoderStatus())});
            }
            if(action==="enqueue"){
                ensure(File(x[0]).exists&&File(x[1]).exists,"Source or preset missing");
                var target=dest(x[2]);
                var job=app.getFrontend().addFileToBatch(x[0],"",x[1],target.fsName);
                ensure(job,"Encoder rejected job");
                return json({queued:true,output:target.fsName});
            }
            throw Error("Unknown ME action");
        }
        if(module==="br"){
            if(action==="status")return json({version:String(app.version),folder:String(app.document.presentationPath)});
            if(action==="selected"){var sel=app.document.selections;for(i=0;i<sel.length;i++)items.push(sel[i].spec.fsName);return json({files:items});}
            throw Error("Unknown Bridge action");
        }
        if(module==="ae"){
            var proj=app.project;
            ensure(proj,"No project");
            var current=proj.file?proj.file.fsName:"";
            if(action==="status")return json({version:String(app.version),path:current,revision:proj.revision,items:proj.numItems,queued:proj.renderQueue.numItems});
            if(action==="jobs"){
                for(i=1;i<=proj.renderQueue.numItems;i++){
                    var jobItem=proj.renderQueue.item(i);
                    items.push({index:i,comp:jobItem.comp.id,enabled:jobItem.render,status:String(jobItem.status),file:jobItem.outputModule(1).file?jobItem.outputModule(1).file.fsName:null});
                }
                return json({jobs:items});
            }
            if(action==="comps"){
                for(i=1;i<=proj.numItems;i++){item=proj.item(i);if(item instanceof CompItem)items.push({id:item.id,name:item.name,width:item.width,height:item.height,fps:item.frameRate,seconds:item.duration});}
                return json({comps:items});
            }
            function comp(id){var c=proj.itemByID(Number(id));ensure(c instanceof CompItem,"Invalid comp ID");return c;}
            var c,layer;
            if(action==="layers"){
                c=comp(x[0]);for(i=1;i<=c.numLayers;i++){layer=c.layer(i);items.push({index:i,id:layer.id,name:layer.name,start:layer.inPoint,end:layer.outPoint,enabled:layer.enabled});}
                return json({layers:items});
            }
            ensure(current===project&&String(proj.revision)===seq,"Project changed");
            if(action==="render"){
                var queue=proj.renderQueue;
                ensure(!queue.rendering&&queue.numItems===1,"Require exactly one render job");
                var one=queue.item(1);
                ensure(one.render && one.numOutputModules===1 && one.outputModule(1).file,"Require one enabled output");
                var targetFile=one.outputModule(1).file;
                ensure(targetFile.fsName===File(x[0]).fsName && !targetFile.exists,"Check output path");
                queue.render();
                ensure(one.status===RQItemStatus.DONE && targetFile.exists,"Render not completed");
                return json({rendered:targetFile.fsName});
            }
            if(action==="save-as"){proj.save(dest(x[0]));return json({saved:proj.file.fsName});}
            if(action==="frame"){
                c=comp(x[0]);ensure(+x[1]<c.duration,"Frame outside comp");c.saveFrameToPng(+x[1],dest(x[2]));return json({output:x[2]});
            }
            app.beginUndoGroup("Adobe CLI "+action);
            try{
                if(action==="comp"){
                    c=proj.items.addComp(x[0],+x[1],+x[2],1,+x[3],+x[4]);
                    return json({id:c.id,name:c.name});
                }
                c=comp(x[0]);
                if(action==="text"){
                    layer=c.layers.addText(x[1]);
                    var prop=layer.property("ADBE Text Properties").property("ADBE Text Document"),style=prop.value;
                    style.fontSize=Math.max(10,c.height/10);style.justification=ParagraphJustification.CENTER_JUSTIFY;prop.setValue(style);
                    layer.property("ADBE Transform Group").property("ADBE Position").setValue([c.width/2,c.height/2]);
                }else if(action==="media"){
                    var io=new ImportOptions(File(x[1]));io.sequence=false;
                    layer=c.layers.add(proj.importFile(io));
                }else if(action==="fade"){
                    layer=c.layer(+x[1]);
                    var opacity=layer.property("ADBE Transform Group").property("ADBE Opacity");
                    ensure(!opacity.numKeys&&!opacity.expressionEnabled&&+x[2]<layer.outPoint-layer.inPoint,"Existing animation or invalid duration");
                    var base=opacity.value;opacity.setValueAtTime(layer.inPoint,0);opacity.setValueAtTime(layer.inPoint+(+x[2]),base);
                }else if(action==="queue"){
                    var out=dest(x[1]),rq=proj.renderQueue.items.add(c);
                    try{
                        rq.outputModule(1).file=out;
                        var actual=rq.outputModule(1).file;
                        ensure(actual.fsName===out.fsName&&!actual.exists,"Default module requires "+actual.fsName);
                    }catch(e){rq.remove();throw e;}
                    return json({queued:proj.renderQueue.numItems,file:actual.fsName});
                }else throw Error("Unknown AE action");
                return json({comp:c.id,layer:layer.index,name:layer.name});
            }finally{app.endUndoGroup();}
        }
        ensure(module==="pr","Invalid module");

        var p=app.project, s=p&&p.activeSequence, i,j,k,list=[],tr,clip;
        if(action==='status')return json({version:String(app.version),project:p?String(p.name):null,path:p?String(p.path):null,active:s?s.name:null,sequenceId:s?String(s.sequenceID):null});
        // app.newProject is a host API; never close, save-as, or replace a user's open project.
        if(action==="new-project"){
            var destProject=File(x[0]);
            ensure(/\.prproj$/i.test(destProject.name)&&destProject.parent.exists&&!destProject.exists&&!Folder(x[0]).exists,"Project target must be a new .prproj in an existing folder");
            ensure(typeof app.isDocumentOpen==="function"&&app.isDocumentOpen()===false&&!(p&&(p.path||p.name||s)),"Cannot confirm an empty Premiere session; close open projects yourself");
            ensure(typeof app.newProject==="function","Premiere newProject API unavailable");
            ensure(app.newProject(destProject.fsName)===true,"Premiere did not confirm project creation; inspect the target before retrying");
            var created=app.project;
            ensure(created&&created.path&&File(created.path).fsName===destProject.fsName&&File(x[0]).exists,"New project path not verified; do not retry blindly");
            return json({created:true,project:created.name,path:destProject.fsName,outputs:[destProject.fsName]});
        }
        if(!p)throw Error('No project');
        if(action==='sequences'){
            for(i=0;i<p.sequences.numSequences;i++){
                var q=p.sequences[i];
                list.push({name:q.name,id:String(q.sequenceID),video:q.videoTracks.numTracks,audio:q.audioTracks.numTracks});
            }
            return json({sequences:list});
        }
        if(action==='bins'){
            var children=p.rootItem.children;
            for(i=0;i<children.numItems;i++)list.push({name:children[i].name,type:children[i].type});
            return json({items:list});
        }
        if(action==='timeline'){
            if(!s)throw Error('No active sequence');
            for(k=0;k<2;k++){
                var tracks=k?s.audioTracks:s.videoTracks;
                for(i=0;i<tracks.numTracks;i++){
                    tr=tracks[i];
                    for(j=0;j<tr.clips.numItems;j++){
                        clip=tr.clips[j];
                        list.push({track:(k?'A':'V')+(i+1),name:clip.name,start:clip.start.seconds,end:clip.end.seconds});
                    }
                }
            }
            return json({sequence:s.name,clips:list});
        }
        if(action==='audio-effects'){
            // QE DOM 是 Premiere 的非公开接口；效果名随界面语言。
            app.enableQE();
            var names=qe.project.getAudioEffectList();
            for(i=0;i<names.length;i++)list.push(String(names[i]));
            return json({effects:list});
        }
        if(!project || project!==String(p.path))throw Error('Project changed or not saved');
        
        if(action==="assemble"){
            // x = [序列名, 文件, 入点秒, 出点秒, ...]。缺的素材先导入；每段建子剪辑放进新素材箱，再按顺序建序列。
            var seqName=x[0],need=[],seen={},fp,found,n;
            for(i=0;i<p.sequences.numSequences;i++)ensure(p.sequences[i].name!==seqName,"Duplicate sequence name");
            for(i=1;i<x.length;i+=3){
                fp=File(x[i]);ensure(fp.exists,"Missing media: "+x[i]);
                found=p.rootItem.findItemsMatchingMediaPath(fp.fsName,1);
                if(!(found&&found.length)&&!seen[fp.fsName]){seen[fp.fsName]=1;need.push(fp.fsName);}
            }
            if(need.length)ensure(p.importFiles(need,true,p.rootItem,false),"Import failed");
            // 先解析每个文件的主剪辑；建出子剪辑后按路径查找可能会返回子剪辑。
            var masters={};
            for(i=1;i<x.length;i+=3){
                fp=File(x[i]).fsName;if(masters[fp])continue;
                found=p.rootItem.findItemsMatchingMediaPath(fp,1);
                ensure(found&&found.length===1,"Media must be in project exactly once: "+x[i]);
                masters[fp]=found[0];
            }
            var bin=p.rootItem.createBin(seqName+" 粗剪片段");
            ensure(bin,"Could not create bin");
            var subs=[];
            for(i=1,n=1;i<x.length;i+=3,n++){
                var tIn=new Time(),tOut=new Time();tIn.seconds=+x[i+1];tOut.seconds=+x[i+2];
                var sub=masters[File(x[i]).fsName].createSubClip(seqName+"-"+n,tIn,tOut,0,1,1);
                ensure(sub,"Subclip failed at cut "+n);
                sub.moveBin(bin);subs.push(sub);
            }
            var made=p.createNewSequenceFromClips(seqName,subs,p.rootItem);
            ensure(made,"Could not create sequence");
            return json({created:seqName,sequenceId:made.sequenceID?String(made.sequenceID):"",cuts:subs.length,bin:String(bin.name),imported:need});
        }
        if(action==="import-ae"){
            // x=[aep, 合成名|*]。把 AE 合成以 Dynamic Link 导入工程根目录（Premiere 把项命名为「合成名/工程文件名」）。
            // 该合成已链接过就跳过，重试不会产生重复项；* 导入全部合成，工程里已有该 aep 的链接时拒绝。
            var aep=File(x[0]);ensure(aep.exists,"Missing AE project");
            var suffix="/"+File.decode(aep.name);// name 是 URI 编码的，中文或空格文件名须解码
            function linked(){
                var out=[],found=p.rootItem.findItemsMatchingMediaPath(aep.fsName,1);
                for(var w=0;found&&w<found.length;w++){
                    var it=found[w],nm=String(it.name),r={comp:nm.slice(-suffix.length)===suffix?nm.slice(0,nm.length-suffix.length):nm,name:nm,nodeId:String(it.nodeId),mediaPath:String(it.getMediaPath())};
                    try{r.offline=it.isOffline();}catch(e){r.offline=null;}
                    out.push(r);
                }
                return out;
            }
            var before=linked(),seen={};
            for(i=0;i<before.length;i++)seen[before[i].nodeId]=1;
            if(x[1]!=="*"){
                for(i=0;i<before.length;i++)if(before[i].comp===x[1])return json({linked:[],skipped:[before[i]],project:String(p.path)});
            }else ensure(before.length===0,"This AE project is already linked here; name the comp instead of *");
            var accepted=x[1]==="*"?p.importAllAEComps(aep.fsName,p.rootItem):p.importAEComps(aep.fsName,[x[1]],p.rootItem);
            var added=[],after=linked();
            for(i=0;i<after.length;i++)if(!seen[after[i].nodeId])added.push(after[i]);
            ensure(added.length>0,"No composition was linked (accepted="+accepted+"); check the comp name: "+x[1]);
            var offline=[];for(i=0;i<added.length;i++)if(added[i].offline)offline.push(added[i].name);
            return json({linked:added,skipped:[],offline:offline,project:String(p.path)});
        }
        if(action==="import-xml"){
            // x = [xml]。交给 Premiere 自带的 FCP XML 导入器；按导入前后的序列 ID 找出新建的序列并回读。
            // 素材链接是异步的：刚导入时可能短暂显示离线，最多等约 10 秒再定论。
            var xf=File(x[0]);ensure(xf.exists,"Missing XML: "+x[0]);
            var TICKS=254016000000,before={},made=[],offline,tries;
            for(i=0;i<p.sequences.numSequences;i++)before[String(p.sequences[i].sequenceID)]=1;
            ensure(p.importFiles([xf.fsName],true,p.rootItem,false),"Import failed");
            var describe=function(q){
                var clips=[],off=0,kk,ii,jj,trs,c,pi,isOff,mp;
                for(kk=0;kk<2;kk++){
                    trs=kk?q.audioTracks:q.videoTracks;
                    for(ii=0;ii<trs.numTracks;ii++)for(jj=0;jj<trs[ii].clips.numItems;jj++){
                        c=trs[ii].clips[jj];pi=c.projectItem;isOff=false;mp="";
                        try{isOff=!!(pi&&pi.isOffline());}catch(e1){}
                        try{mp=pi?String(pi.getMediaPath()):"";}catch(e2){}
                        if(isOff)off++;
                        clips.push({track:(kk?"A":"V")+(ii+1),name:String(c.name),start:c.start.seconds,end:c.end.seconds,
                            "in":c.inPoint.seconds,out:c.outPoint.seconds,offline:isOff,media:mp});
                    }
                }
                var tb=Number(q.timebase);
                return {name:String(q.name),id:String(q.sequenceID),width:q.frameSizeHorizontal,height:q.frameSizeVertical,
                    timebase:String(q.timebase),fps:tb>0?Math.round(TICKS/tb*1000)/1000:null,
                    duration:Number(q.end)/TICKS,clips:clips,offline:off};
            };
            for(tries=0;tries<=40;tries++){
                made=[];offline=0;
                for(i=0;i<p.sequences.numSequences;i++){
                    var nq=p.sequences[i];if(before[String(nq.sequenceID)])continue;
                    var d=describe(nq);made.push(d);offline+=d.offline;
                }
                if(made.length&&!offline)break;
                if(tries<40)$.sleep(250);
            }
            ensure(made.length,"The XML created no sequence");
            return json({xml:xf.fsName,sequences:made,offline:offline,partial:offline>0});
        }
        if(action==="create"){
            var inputs=[];
            for(i=1;i<x.length;i++){
                var f=File(x[i]);ensure(f.exists,"File missing");
                var matches=p.rootItem.findItemsMatchingMediaPath(f.fsName,1);
                ensure(matches&&matches.length===1,"Import each file once first: "+x[i]);
                inputs.push(matches[0]);
            }
            for(i=0;i<p.sequences.numSequences;i++)ensure(p.sequences[i].name!==x[0],"Duplicate sequence name");
            var made=p.createNewSequenceFromClips(x[0],inputs,p.rootItem);
            ensure(made,"Could not create sequence");return json({created:x[0]});
        }
        if(action==="activate"){ensure(p.openSequence(x[0]),"Unknown sequence ID");return json({active:x[0]});}
        if(action==="save"){p.save();return json({saved:p.path});}
        if(action==="append"){
            ensure(s&&seq===String(s.sequenceID),"No active sequence");
            var media=p.rootItem.findItemsMatchingMediaPath(File(x[0]).fsName,1);
            ensure(media&&media.length===1,"Import file exactly once first");
            var t=new Time();t.ticks=String(s.end);
            ensure(s.insertClip(media[0],t,0,0)!==false,"Insert failed");return json({at:t.seconds,file:x[0]});
        }
if(action==='import'){
            // 多文件一次导入。已在工程里的跳过；导入后逐个核对，找不到的记为失败。
            var paths=x.length?x:[path],todo=[],skipped=[],done=[],failed=[],fp,found;
            for(i=0;i<paths.length;i++){
                fp=File(paths[i]);
                if(!fp.exists)throw Error('Missing media: '+paths[i]);
                found=p.rootItem.findItemsMatchingMediaPath(fp.fsName,1);
                if(found&&found.length)skipped.push(fp.fsName);else todo.push(fp.fsName);
            }
            if(todo.length&&!p.importFiles(todo,true,p.rootItem,false))throw Error('Import failed');
            for(i=0;i<todo.length;i++){
                found=p.rootItem.findItemsMatchingMediaPath(todo[i],1);
                if(found&&found.length)done.push(todo[i]);else failed.push(todo[i]);
            }
            return json({imported:done,skipped:skipped,failed:failed,partial:failed.length>0});
        }
        if(!s||seq!==String(s.sequenceID))throw Error('Sequence changed');
        
        if(action==="export"){
            var outFile=dest(x[0]);
            ensure(s.exportAsMediaDirect(outFile.fsName,x[1],0),"Export failed");return json({output:x[0]});
        }
        if(action==="encode"){
            // 送进 Media Encoder 队列并开始编码；文件由 ME 异步写出，用 adobe me wait 核验。
            var encFile=dest(x[0]),enc=app.encoder;
            ensure(enc&&typeof enc.encodeSequence==="function","Media Encoder API unavailable");
            if(x[2]!=="me-running")enc.launchEncoder();
            var jobId=enc.encodeSequence(s,encFile.fsName,x[1],enc.ENCODE_ENTIRE,0);
            ensure(jobId&&String(jobId)!=="0","Media Encoder rejected the sequence");
            enc.startBatch();
            return json({queued:true,jobId:String(jobId),sequence:String(s.name),pending:encFile.fsName,preset:x[1]});
        }
        if(action==="volume"||action==="audio-effect"){
            // 片段号可为 all：对该音频轨上的每个片段执行。
            var aIdx=Number(x[0].substr(1))-1,aTrack=s.audioTracks[aIdx];
            ensure(x[0].charAt(0)==="A"&&aTrack,"Audio track not found");
            var picks=[];
            if(x[1]==="all"){for(i=0;i<aTrack.clips.numItems;i++)picks.push(i);}
            else picks.push(+x[1]-1);
            ensure(picks.length>0,"Track has no clips");
            for(i=0;i<picks.length;i++)ensure(aTrack.clips[picks[i]],"Clip not found: "+(picks[i]+1));
            var done=[];
            if(action==="volume"){
                // 片段音量的内部值与分贝：dB = 20*log10(值) + 15。
                var db=+x[2],target=Math.pow(10,(db-15)/20);
                var plan=[],touched=[],entry;
                function mode(prop,n){
                    var on=prop.isTimeVarying();
                    ensure(on===true||on===false,"Unknown automation state on clip "+n);
                    if(on){
                        var keys=prop.getKeys(); // public API: Time[] or numeric zero for no keys
                        ensure(keys===0||Object.prototype.toString.call(keys)==="[object Array]","Cannot read volume keys on clip "+n);
                        ensure(keys===0||keys.length===0,"Volume is animated on clip "+n+"; existing keys preserved");
                    }
                    return on;
                }
                function scalar(v,n){ensure(typeof v==="number"&&isFinite(v)&&v>=0,"Invalid volume readback on clip "+n);return v;}
                function near(a,b){return Math.abs(a-b)<=Math.max(0.000000001,Math.abs(b)*0.00001);}
                function readLevel(e,on){return scalar(on?e.prop.getValueAtTime(e.at):e.prop.getValue(),e.n);}
                function setMode(e,on){
                    e.prop.setTimeVarying(on);
                    ensure(mode(e.prop,e.n)===on,"Volume automation mode was not changed on clip "+e.n);
                }
                function setLevel(e,v){
                    var rc=e.prop.setValue(v,1);
                    ensure((rc===0||typeof rc==="undefined")&&near(readLevel(e,false),v),"Volume value was not confirmed on clip "+e.n);
                }
                // Preflight every selected clip before touching the first.
                for(i=0;i<picks.length;i++){
                    clip=aTrack.clips[picks[i]];var level=null;
                    for(j=0;j<clip.components.numItems&&!level;j++){
                        var vc=clip.components[j];
                        if(vc.displayName==="Volume"||vc.displayName==="音量"){
                            for(k=0;k<vc.properties.numItems;k++){
                                var vp=vc.properties[k];
                                if(vp.displayName==="Level"||vp.displayName==="级别"){level=vp;break;}
                            }
                        }
                    }
                    ensure(level,"Volume level not found on clip "+(picks[i]+1));
                    entry={n:picks[i]+1,name:clip.name,at:clip.inPoint,prop:level};
                    entry.on=mode(level,entry.n);entry.old=readLevel(entry,entry.on);
                    // The API also uses 0 for a failed read. Never invent a rollback value for a muted/unreadable clip.
                    ensure(entry.old>0,"Cannot distinguish mute from a failed volume read on clip "+entry.n);plan.push(entry);
                }
                try{
                    for(i=0;i<plan.length;i++){
                        entry=plan[i];
                        ensure(mode(entry.prop,entry.n)===entry.on&&near(readLevel(entry,entry.on),entry.old),"Volume changed on clip "+entry.n);
                        if(!near(entry.old,target)){
                            touched.push(entry);
                            if(entry.on)setMode(entry,false); // only after confirmed zero keys
                            setLevel(entry,target);
                        }
                        var got=readLevel(entry,mode(entry.prop,entry.n));
                        ensure(near(got,target),"Volume readback mismatch on clip "+entry.n);
                        done.push({clip:entry.n,name:entry.name,db:Math.round((20*Math.log(got)/Math.LN10+15)*100)/100});
                    }
                }catch(failure){
                    var uncertain=[];
                    for(var r=touched.length-1;r>=0;r--){
                        entry=touched[r];
                        try{
                            var on=mode(entry.prop,entry.n);
                            if(!near(readLevel(entry,on),entry.old)){
                                if(on)setMode(entry,false);
                                setLevel(entry,entry.old);
                            }
                            if(mode(entry.prop,entry.n)!==entry.on)setMode(entry,entry.on);
                            ensure(near(readLevel(entry,entry.on),entry.old),"restore mismatch");
                        }catch(restoreError){uncertain.push(entry.n);}
                    }
                    throw Error(String(failure)+(uncertain.length?"; could not verify rollback on clip(s) "+uncertain.join(",")+"; inspect before retry":"; original levels verified"));
                }
                return json({track:x[0],volume:db,clips:done});
            }
            app.enableQE();
            var qs=qe.project.getActiveSequence();ensure(qs,"QE sequence unavailable");
            var qt=qs.getAudioTrackAt(aIdx);ensure(qt,"QE track unavailable");
            var fxObj=qe.project.getAudioEffectByName(x[2]);ensure(fxObj,"Unknown audio effect: "+x[2]+" (see adobe pr audio-effects)");
            var qItems=[];
            for(i=0;i<qt.numItems;i++){var it=qt.getItemAt(i);if(it&&it.type!=="Empty")qItems.push(it);}
            ensure(qItems.length===aTrack.clips.numItems,"QE and DOM clip counts differ");
            for(i=0;i<picks.length;i++){
                clip=aTrack.clips[picks[i]];
                var before=clip.components.numItems;
                qItems[picks[i]].addAudioEffect(fxObj);
                var after=clip.components.numItems;
                ensure(after===before+1,"Effect not added on clip "+(picks[i]+1));
                done.push({clip:picks[i]+1,name:clip.name,effect:String(clip.components[after-1].displayName)});
            }
            return json({track:x[0],effect:x[2],clips:done});
        }
        if(action==="trim"||action==="move"||action==="effects"||action==="opacity"||action==="fade"){
            var track=x[0].toUpperCase(),idx=Number(track.substr(1))-1;
            tr=track.charAt(0)==="V"?s.videoTracks[idx]:s.audioTracks[idx];ensure(tr,"Track not found");
            clip=tr.clips[+x[1]-1];ensure(clip,"Clip not found");
            if(action==="effects"){
                var parts=[];for(i=0;i<clip.components.numItems;i++)parts.push({name:clip.components[i].displayName,id:clip.components[i].matchName});
                return json({components:parts});
            }
            if(action==="opacity"||action==="fade"){
                for(i=0;i<clip.components.numItems;i++){
                    var fx=clip.components[i];
                    if(fx.matchName==="AE.ADBE Opacity"||fx.matchName==="ADBE Opacity"||fx.displayName==="Opacity"||fx.displayName==="不透明度"){
                        for(j=0;j<fx.properties.numItems;j++){
                            var prop=fx.properties[j];
                            if(prop.displayName==="Opacity"||prop.displayName==="不透明度"){
                                ensure(!prop.isTimeVarying(),"Opacity is animated");
                                if(action==="fade"){
                                    var length=+x[2],original=prop.getValue(),from=clip.inPoint.seconds,to=clip.outPoint.seconds;
                                    ensure(length*2<to-from,"Fade must be shorter than half the clip");
                                    var times=[from,from+length,to-length,to],levels=[0,original,original,0];
                                    ensure(prop.areKeyframesSupported(),"Keyframes unavailable");
                                    prop.setTimeVarying(true);
                                    for(var m=0;m<4;m++){
                                        var at=new Time();at.seconds=times[m];
                                        prop.addKey(at);prop.setValueAtKey(at,levels[m],true);
                                    }
                                    return json({keys:prop.getKeys().length,seconds:length});
                                }
                                prop.setValue(+x[2],true);
                                return json({opacity:prop.getValue()});
                            }
                        }
                    }
                }
                throw Error("Opacity not found");
            }
            var delta=Number(x[2]),start=clip.start.seconds,stop=clip.end.seconds;
            if(action==="trim"){
                ensure(stop-start>delta,"Trim exceeds duration");
                var end=new Time();end.seconds=stop-delta;clip.end=end;
            }else{
                ensure(start+delta>=0,"Before zero");
                for(i=0;i<tr.clips.numItems;i++)if(i!==+x[1]-1){
                    ensure(tr.clips[i].end.seconds<=start+delta||tr.clips[i].start.seconds>=stop+delta,"Overlap");
                }
                var dt=new Time();dt.seconds=delta;clip.move(dt);
            }
            return json({start:clip.start.seconds,end:clip.end.seconds});
        }
if(action==='marker'){
            var time=s.getPlayerPosition().seconds;
            var m=s.markers.createMarker(time);m.name=path;
            return json({marker:path,seconds:time});
        }
        throw Error('Unsupported command');
    }catch(e){return json({error:String(e)});}
    finally{if(aeQuiet)try{app.endSuppressDialogs(false);}catch(e){}}
}


