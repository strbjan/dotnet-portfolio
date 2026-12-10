const {spawn}=require('node:child_process');
const {randomBytes}=require('node:crypto');
const {mkdirSync}=require('node:fs');
const {join,resolve}=require('node:path');

function startBackend(backendDir,dataDir) {
  const root=resolve(backendDir), profile=resolve(dataDir);
  mkdirSync(profile,{recursive:true});
  const binary=join(root,process.platform==='win32'?'Linienlage.Server.exe':'Linienlage.Server');
  const token=randomBytes(32).toString('hex');
  // Do not inherit application configuration overrides from other .NET apps.
  const env={};
  for(const [key,value] of Object.entries(process.env))if(!/^(ASPNETCORE_|DOTNET_|LINIENLAGE_)/i.test(key))env[key]=value;
  Object.assign(env,{
    ASPNETCORE_ENVIRONMENT:'Production',Logging__LogLevel__Microsoft_Hosting_Lifetime:'Information',
    LINIENLAGE_STATIC:join(root,'wwwroot'), LINIENLAGE_DB:join(profile,'linienlage.db'), LINIENLAGE_DESKTOP_TOKEN:token
  });
  const child=spawn(binary,['--urls','http://127.0.0.1:0'],{cwd:root,env,windowsHide:true,stdio:['pipe','pipe','pipe']});
  let origin, closed=false, diagnostics='';
  child.stdin.on('error',()=>{});
  const ready=new Promise((fulfill,fail)=>{
    const wait=setTimeout(()=>{child.kill();fail(new Error('Der lokale Linienlage-Dienst hat nicht rechtzeitig gestartet.'));},20000);
    child.once('error',e=>{closed=true;clearTimeout(wait);fail(e);});
    child.once('exit',code=>{closed=true;clearTimeout(wait);fail(new Error('Der lokale Linienlage-Dienst wurde beendet ('+code+'). '+diagnostics.slice(-300)));});
    let stdout='';
    child.stdout.on('data',bytes=>{
      if(origin)return;
      stdout=(stdout+bytes.toString('utf8')).slice(-8192);
      const m=stdout.match(/Now listening on: (http:\/\/127\.0\.0\.1:[1-9][0-9]{0,4})\r?\n/);
      if(m) {
        const candidate=new URL(m[1]);
        if(candidate.hostname==='127.0.0.1'&&candidate.port) {
          origin=candidate.origin;clearTimeout(wait);fulfill(origin);
        }
      }
    });
    child.stderr.on('data',bytes=>{diagnostics=(diagnostics+bytes.toString('utf8')).slice(-1500);});
  });
  async function stop() {
    if(closed)return;
    const exited=new Promise(done=>child.once('close',done));
    child.stdin.end();
    const timer=setTimeout(()=>{if(!closed)child.kill();},3000);
    try {await exited;}finally{clearTimeout(timer);}
  }
  async function forward(nativeRequest) {
    const url=new URL(nativeRequest.url);
    if(url.protocol!=='linienlage:'||url.host!=='app'||url.username||url.password)
      return new Response('Nicht gefunden',{status:404});
    if(!['GET','HEAD'].includes(nativeRequest.method))return new Response(null,{status:405});
    const path=url.pathname+(url.search||'');
    // Build the upstream URL from the fixed authority, never accept a renderer-supplied target.
    const dest=new URL(await ready);
    dest.pathname=url.pathname;
    dest.search=url.search;
    const response=await fetch(dest,{method:nativeRequest.method,
      headers:{'X-Linienlage-Session':token,'Accept-Encoding':'identity'},
      signal:AbortSignal.timeout(14000),redirect:'manual'});
    const headers=new Headers(response.headers);
    for(const k of ['content-length','content-encoding','set-cookie','server','location'])headers.delete(k);
    headers.set('Content-Security-Policy',"default-src 'self'; base-uri 'self'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; connect-src 'self'; form-action 'none'");
    if(path==='/')headers.set('Cache-Control','no-store');
    return new Response(nativeRequest.method==='HEAD'||[204,304].includes(response.status)?null:response.body,
      {status:response.status,headers});
  }
  return {ready,token,forward,stop,child};
}
module.exports={startBackend};
