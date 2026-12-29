'use strict';
const api=window.__adobe_cep__,fs=window.cep.fs;
const env=JSON.parse(api.getHostEnvironment());
const ids={PPRO:"pr",AEFT:"ae",AME:"me",KBRG:"br",PHXS:"ps",PHSP:"ps",AUDT:"au",AUDITION:"au"};
const host=ids[env.appId]||ids[env.appName];
// file:///C:/x 去掉三个斜杠，file:///Users/x 只去掉两个：Mac 路径开头的 / 不能丢。
function folder(k){return decodeURI(api.getSystemPath(k)).replace(/^file:\/+(?=[A-Za-z]:)/, '').replace(/^file:\/\/(?=\/)/, '').replace(/\\/g,'/');}
const base=folder('userData')+'/AdobeCLI/',root=base+host+'-',info=document.getElementById('info');
let busy=false;
info.textContent='Adobe CLI 1.0.0 · '+host;
// 宿主脚本只从磁盘读一次。首次调用时定义到 ExtendScript 全局，之后只传参数，免去每次重新解析约 13 KB 源码。
// 全局名带源码哈希，扩展更新后不会调用引擎里残留的旧版本。
let src=null,fn='';
function load(){
    if(src!==null)return true;
    const r=fs.readFile(folder('extension')+(host==='ps'?'/ps.jsx':'/actions.jsx'));
    if(r.err)return false;
    let h=5381;
    for(let i=0;i<r.data.length;i++)h=((h<<5)+h+r.data.charCodeAt(i))|0;
    src=r.data;fn='__adobecli_'+(h>>>0).toString(16);
    return true;
}
const MISSING='__ADOBECLI_UNDEFINED__';
function tick(){
    if(!host||busy)return;
    let request=root+'request.json';
    if(fs.stat(request).err){
        if(host!='pr'||fs.stat(base+'request.json').err)return;
        request=base+'request.json';
    }
    const r=fs.readFile(request);if(r.err)return;
    let q;
    try{q=JSON.parse(r.data)}catch(e){return;}
    if(!/^[a-f0-9]{32}$/.test(q.id)||typeof q.action!=='string')return;
    // 应用前缀既隔离各宿主的在途请求，也让 CLI 只检查当前应用的 .running。
    const key=root+q.id;
    if(fs.rename(request,key+'.running').err)return;
    busy=true;
    function finish(v){
        const tmp=key+'.tmp';
        if(!fs.writeFile(tmp,v).err)fs.rename(tmp,key+'.json');
        fs.deleteFile(key+'.running');busy=false;
        info.textContent=host+' · '+q.action;
    }
    if(!(Date.now()<q.expires))return finish('{"error":"Request expired"}');
    if(!load())return finish('{"error":"Missing actions.jsx"}');
    const args=JSON.stringify([host,q]).replace(/[\u0080-\uffff]/g,c=>'\\u'+c.charCodeAt(0).toString(16).padStart(4,'0'));
    const g='$.global.'+fn;
    api.evalScript('typeof '+g+'==="function"?'+g+'.apply(null,'+args+'):"'+MISSING+'"',v=>{
        if(v!==MISSING)return finish(v||'{"error":"No host response"}');
        api.evalScript('('+g+'=('+src+'\n)).apply(null,'+args+')',w=>finish(w||'{"error":"No host response"}'));
    });
}
function start(){
    if(host){
        const ready=()=>fs.writeFile(root+'ready',String(Date.now()));
        ready();setInterval(ready,3000);
    }
    setInterval(tick,25);
}
// Premiere 的 Dynamic Link 和 aerender 会在后台另起一个没有界面的 AE，它同样加载本扩展。
// 只让带界面的 AE 收命令、写心跳，否则请求会随机落到后台那个空工程里。
if(host==='ae')api.evalScript('app.isUISuppressed',v=>{if(v!=='true')start();else info.textContent='Adobe CLI 1.0.0 · ae (background)';});
else start();
