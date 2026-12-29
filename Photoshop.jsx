#target photoshop
(function(q,output) {
    function quote(x) {
        return '"'+String(x).replace(/\\/g,'\\\\').replace(/"/g,'\\"').replace(/[\x00-\x1f]/g,function(c){return '\\u'+('000'+c.charCodeAt(0).toString(16)).slice(-4);})+'"';
    }
    function json(x){
        if(x===null||typeof x==='undefined')return 'null';
        if(typeof x==='string')return quote(x);
        if(typeof x!=='object')return String(x);
        var a=[],i;
        if(x instanceof Array){for(i=0;i<x.length;i++)a.push(json(x[i]));return '['+a.join(',')+']';}
        for(i in x)if(x.hasOwnProperty(i))a.push(quote(i)+':'+json(x[i]));
        return '{'+a.join(',')+'}';
    }
    function describe(d){return {id:d.id,name:d.name,width:d.width.as('px'),height:d.height.as('px'),saved:d.saved};}
    function walk(parent,rows,depth){
        var found=null;
        for(var i=0;i<parent.layers.length;i++){
            var l=parent.layers[i];
            rows.push({id:l.id,name:l.name,depth:depth,visible:l.visible,kind:l.typename==='LayerSet'?'Group':String(l.kind)});
            if(String(l.id)===q.value)found=l;
            if(l.typename==='LayerSet')found=walk(l,rows,depth+1)||found;
        }
        return found;
    }
    // 就地导出：缩放、转 RGB 8 位，JPEG 合并图层后保存副本。调用方负责传入可以修改的文档。
    function save(doc,dest,width,png){
        if(width && doc.width.as('px')>width)doc.resizeImage(UnitValue(width,'px'),null,null,ResampleMethod.BICUBIC);
        if(doc.mode!==DocumentMode.RGB)doc.changeMode(ChangeMode.RGB);
        if(doc.bitsPerChannel!==BitsPerChannelType.EIGHT)doc.bitsPerChannel=BitsPerChannelType.EIGHT;
        var opts=png?new PNGSaveOptions():new JPEGSaveOptions();
        if(!png){doc.flatten();opts.quality=11;}
        if(dest.exists)throw Error('Output exists');
        doc.saveAs(dest,opts,true,Extension.LOWERCASE);
        return {file:dest.fsName,width:doc.width.as('px'),height:doc.height.as('px')};
    }
    function actionSets(){
        var sets=[],i,j,d,n,ref,set;
        for(i=1;;i++){
            ref=new ActionReference();ref.putIndex(stringIDToTypeID('actionSet'),i);
            try{d=executeActionGet(ref);}catch(e){break;}
            set={name:d.getString(stringIDToTypeID('name')),actions:[]};
            n=d.hasKey(stringIDToTypeID('numberOfChildren'))?d.getInteger(stringIDToTypeID('numberOfChildren')):0;
            for(j=1;j<=n;j++){
                ref=new ActionReference();ref.putIndex(stringIDToTypeID('action'),j);ref.putIndex(stringIDToTypeID('actionSet'),i);
                set.actions.push(executeActionGet(ref).getString(stringIDToTypeID('name')));
            }
            sets.push(set);
        }
        return sets;
    }
    function requireAction(setName,name){
        var sets=actionSets(),i,j;
        for(i=0;i<sets.length;i++)if(sets[i].name===setName)for(j=0;j<sets[i].actions.length;j++)if(sets[i].actions[j]===name)return;
        throw Error('Action not found: '+setName+' / '+name);
    }
    function openIds(){var ids={},i;for(i=0;i<app.documents.length;i++)ids[app.documents[i].id]=true;return ids;}
    function openPath(f){
        for(var i=0;i<app.documents.length;i++){
            try{if(app.documents[i].fullName.fsName.toLowerCase()===f.fsName.toLowerCase())return true;}catch(e){}
        }
        return false;
    }
    // 不弹对话框执行动作，并合成一条历史记录，方便在 PS 里一步撤销。
    function play(doc,setName,name){
        var modes=app.displayDialogs;
        try{
            app.displayDialogs=DialogModes.NO;
            doc.suspendHistory('CLI '+name,'app.doAction('+quote(name)+','+quote(setName)+')');
        }finally{app.displayDialogs=modes;}
    }
    function batch(x){
        var png=x[0]==='png',width=+x[1]||0,setName=x[2],name=x[3],done=[],failed=[],i;
        if(name)requireAction(setName,name);
        var start=app.documents.length?app.activeDocument:null,modes=app.displayDialogs;
        try{
            app.displayDialogs=DialogModes.NO;
            for(i=4;i+1<x.length;i+=2){
                var f=File(x[i]),out=File(x[i+1]),doc=null,id=null,stamp;
                try{
                    if(!f.exists)throw Error('Source missing');
                    if(out.exists)throw Error('Output exists');
                    if(openPath(f))throw Error('Already open in Photoshop, skipped');
                    stamp=f.modified.getTime();
                    var before=openIds();
                    doc=app.open(f);id=doc.id;
                    if(name){
                        play(doc,setName,name);
                        if(!openIds()[id]){doc=null;throw Error('Action closed the document');}
                        if(app.activeDocument.id!==id)throw Error('Action switched to another document');
                        var after=openIds(),k;
                        for(k in after)if(after.hasOwnProperty(k)&&!before[k]&&+k!==id)throw Error('Action opened another document');
                    }
                    var r=save(doc,out,width,png);
                    if(File(x[i]).modified.getTime()!==stamp)throw Error('Action modified the source file; output written to '+r.file);
                    r.source=f.fsName;done.push(r);
                }catch(e){failed.push({source:f.fsName,error:String(e)});}
                finally{
                    if(id!==null&&openIds()[id]){
                        for(var m=0;m<app.documents.length;m++)if(app.documents[m].id===id){app.documents[m].close(SaveOptions.DONOTSAVECHANGES);break;}
                    }
                }
            }
        }finally{
            app.displayDialogs=modes;
            try{if(start)app.activeDocument=start;}catch(e){}
        }
        return {processed:done.length,failed:failed.length,partial:failed.length>0,results:done,errors:failed};
    }
    function run(){
        if(Date.now && Date.now()>q.expires)throw Error('Request expired');
        if(new Date().getTime()>q.expires)throw Error('Request expired');
        var docs=app.documents,n=docs.length,d=n?app.activeDocument:null,a=[],i;
        if(q.action==='status')return {version:app.version,count:n,active:d?describe(d):null};
        if(q.action==='docs'){for(i=0;i<n;i++)a.push(describe(docs[i]));return {documents:a};}
        if(q.action==='open')return describe(app.open(File(q.value)));
        if(q.action==='actions')return {sets:actionSets()};
        if(q.action==='batch')return batch(q.args||[]);
        if(!d)throw Error('No active document');
        if(q.doc && String(d.id)!==q.doc)throw Error('Document changed');
        if(q.action==='export'){
            var dest=File(q.value);
            if(dest.exists)throw Error('Output exists');
            var copy=d.duplicate();
            try{return save(copy,dest,q.width,/\.png$/i.test(q.value));}
            finally{copy.close(SaveOptions.DONOTSAVECHANGES);app.activeDocument=d;}
        }
        var x=q.args||[],s=stringIDToTypeID,ch=charIDToTypeID,desc,ref,temp;
        if(q.action==='action'){
            requireAction(x[0],x[1]);
            play(d,x[0],x[1]);
            return {set:x[0],action:x[1],active:app.documents.length?describe(app.activeDocument):null,documents:app.documents.length};
        }
        if(q.action==='psd'){
            var out=File(x[0]);if(out.exists)throw Error("Target exists");
            var settings=new PhotoshopSaveOptions();settings.layers=true;
            d.saveAs(out,settings,true,Extension.LOWERCASE);return {file:out.fsName};
        }
        if(q.action==='duplicate'){var dup=d.activeLayer.duplicate();dup.name=x[0];d.activeLayer=dup;return {id:dup.id,name:dup.name};}
        if(q.action==='tone'||q.action==='curve'){
            temp=d.activeLayer.duplicate();
            try{
                d.activeLayer=temp;
                if(q.action==='tone')temp.adjustBrightnessContrast(+x[0],+x[1]);
                else temp.adjustCurves([[0,0],[128,+x[0]],[255,255]]);
                temp.name="CLI "+q.action+" "+x.join(" ");
                return {id:temp.id,name:temp.name};
            }catch(err){temp.remove();throw err;}
        }
        if(q.action==='select'){
            var left=+x[0],top=+x[1],right=+x[2],bottom=+x[3];
            if(right<=left||bottom<=top||right>d.width.as('px')||bottom>d.height.as('px'))throw Error("Invalid rectangle");
            var units=app.preferences.rulerUnits;
            try{
                app.preferences.rulerUnits=Units.PIXELS;
                d.selection.select([[left,top],[right,top],[right,bottom],[left,bottom]]);
            }finally{app.preferences.rulerUnits=units;}
            return {rectangle:x};
        }
        if(q.action==='subject'){
            desc=new ActionDescriptor();desc.putBoolean(s("sampleAllLayers"),true);
            executeAction(s("autoCutout"),desc,DialogModes.NO);
            var bounds=d.selection.bounds;
            return {bounds:[bounds[0].as("px"),bounds[1].as("px"),bounds[2].as("px"),bounds[3].as("px")]};
        }
        if(q.action==='mask'){
            if(!d.selection.bounds)throw Error("Selection required");
            desc=new ActionDescriptor();ref=new ActionReference();
            desc.putClass(ch("Nw  "),ch("Chnl"));ref.putEnumerated(ch("Chnl"),ch("Chnl"),ch("Msk "));
            desc.putReference(ch("At  "),ref);desc.putEnumerated(ch("Usng"),ch("UsrM"),ch("RvlS"));
            executeAction(ch("Mk  "),desc,DialogModes.NO);return {masked:d.activeLayer.id};
        }
        if(q.action==='smart'){
            executeAction(s("newPlacedLayer"),new ActionDescriptor(),DialogModes.NO);
            return {smart:d.activeLayer.id};
        }
        if(q.action==='replace'){
            if(d.activeLayer.kind!==LayerKind.SMARTOBJECT)throw Error("Select a smart object");
            desc=new ActionDescriptor();desc.putPath(ch("null"),File(x[0]));
            executeAction(s("placedLayerReplaceContents"),desc,DialogModes.NO);
            return {replaced:d.activeLayer.id};
        }
        var layer=walk(d,a,0);
        if(q.action==='layers')return {document:d.id,layers:a};
        if(!layer)throw Error('Layer ID not found');
        if(q.action==='show'||q.action==='hide'){
            layer.visible=q.action==='show';
            return {layer:layer.id,visible:layer.visible};
        }
        throw Error('Unknown command');
    }
    // 整个请求期间关闭 Photoshop 的对话框，打开、存储等遇到提示时取默认值或直接报错，不等人点击。结束后恢复用户原设置。
    var msg,dialogModes=null;
    try{dialogModes=app.displayDialogs;app.displayDialogs=DialogModes.NO;}catch(e){dialogModes=null;}
    try{msg=json(run());}catch(e){msg=json({error:String(e)});}
    finally{if(dialogModes!==null)try{app.displayDialogs=dialogModes;}catch(e){}}
    var f=File(output);f.encoding="UTF8";f.open("w");f.write(msg);f.close();
})(/*REQUEST*/,/*OUTPUT*/);

