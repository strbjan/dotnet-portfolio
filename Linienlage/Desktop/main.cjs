const {app,BrowserWindow,dialog,session,shell}=require('electron');
const {join,resolve}=require('node:path');
const {existsSync,mkdtempSync,writeFileSync}=require('node:fs');
const {tmpdir}=require('node:os');
const {startBackend}=require('./host.cjs');

const allowedSources=new Set([
  'https://www.data.gv.at/katalog/dataset/cfba4373-a654-3e0b-80f8-348738169f95',
  'https://www.data.gv.at/datasets/ac4c2ac5-6be4-4471-bbf4-f09228f5db04?locale=de',
  'https://www.data.gv.at/katalog/datasets/ac478f32-3e3b-4c04-bc7d-aa75069b6367',
  'https://www.data.gv.at/katalog/datasets/80dd5f90-8ed9-49b8-9b6e-d3c40eb46023',
  'https://www.data.gv.at/datasets/1039ed7e-97fb-435f-b6cc-f6a105ba5e09?locale=de'
]);
const proofArg=process.argv.find(a=>a.startsWith('--verify-ui='));
const proof=proofArg?resolve(proofArg.slice('--verify-ui='.length)):null;
app.setName('Linienlage Wien');
if(proof)app.setPath('userData',mkdtempSync(join(tmpdir(),'linienlage-ui-test-')));
let backend, closing=false, window;
if(!app.requestSingleInstanceLock())app.quit();
app.on('second-instance',()=>{if(window&&!window.isDestroyed()){if(window.isMinimized())window.restore();window.focus();}});
app.on('window-all-closed',()=>app.quit());
app.on('before-quit',e=>{
  if(backend&&!closing){e.preventDefault();closing=true;backend.stop().finally(()=>app.quit());}
});
app.whenReady().then(async ()=>{
  const packaged=join(process.resourcesPath,'backend');
  const backendDir=app.isPackaged?packaged:join(__dirname,'.build','backend');
  if(!existsSync(backendDir))throw new Error('Das App-Paket enthält keinen lokalen Linienlage-Dienst.');
  backend=startBackend(backendDir,join(app.getPath('userData'),'live-cache'));
  const origin=await backend.ready;
  const HOME=origin+'/';
  const rendererSession=session.fromPartition('persist:linienlage');
  await rendererSession.cookies.set({url:HOME,name:'LinienlageSession',value:backend.token,path:'/',httpOnly:true,sameSite:'strict'});
  rendererSession.setPermissionRequestHandler((_wc,_permission,answer)=>answer(false));
  rendererSession.setPermissionCheckHandler(()=>false);
  const responses=[];
  if(proof)rendererSession.webRequest.onCompleted(({url,statusCode})=>{
    if(new URL(url).origin===origin)responses.push([new URL(url).pathname,statusCode]);
  });
  window=new BrowserWindow({title:'Linienlage Wien',width:1360,height:940,minWidth:650,minHeight:520,
    show:false,backgroundColor:'#0e1916',autoHideMenuBar:true,
    webPreferences:{session:rendererSession,sandbox:true,contextIsolation:true,nodeIntegration:false,webviewTag:false,devTools:false}});
  const externally=(url)=>{if(allowedSources.has(url))void shell.openExternal(url);};
  window.webContents.setWindowOpenHandler(({url})=>{externally(url);return {action:'deny'};});
  window.webContents.on('will-navigate',(e,url)=>{
    if(url!==HOME){e.preventDefault();externally(url);}
  });
  window.webContents.on('will-attach-webview',e=>e.preventDefault());
  const logs=[];
  if(proof)window.webContents.on('console-message',(event,level,message)=>{
    const line=message??event?.message??level?.message;
    if(line)logs.push(String(line).slice(0,250));
  });
  if(!proof)window.once('ready-to-show',()=>window.show());
  await window.loadURL(HOME);
  if(proof) {
    const until=async (expr)=>{
      const expires=Date.now()+40000;
      do {
        if(await window.webContents.executeJavaScript(expr))return;
        await new Promise(done=>setTimeout(done,150));
      } while(Date.now()<expires);
      const state=await window.webContents.executeJavaScript(`({heading:document.querySelector('h1')?.textContent,mode:document.querySelector('.mode')?.textContent,text:document.body.innerText.slice(0,140)})`);
      throw new Error('Startprüfung fehlgeschlagen: '+JSON.stringify({state,logs:logs.slice(-8),responses:responses.slice(0,25)}));
    };
    await until(`document.querySelectorAll('svg.map .track').length===8 &&
      [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Demo öffnen'&&!b.disabled)`);
    await window.webContents.executeJavaScript(`[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Demo öffnen').click()`);
    await until(`[...document.querySelectorAll('button.alert-item')].some(b=>b.textContent.includes('U3: Betriebsstörung'))`);
    const mapNavigation=await window.webContents.executeJavaScript(`(() => {
      const map=document.querySelector('svg.map'), zoom=document.querySelector('[data-map-zoom="in"]'),
            reset=document.querySelector('[data-map-zoom="reset"]');
      const view=()=>map.getAttribute('viewBox').split(/\\s+/).map(Number);
      const initial=view();
      zoom.click(); zoom.click();
      const larger=view();
      map.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',bubbles:true}));
      const shifted=view();
      reset.click();
      return larger[2]<initial[2] && shifted[0]>larger[0] && shifted[2]===larger[2]
        && view().every((value,i)=>value===initial[i]);
    })()`);
    if(!mapNavigation)throw new Error('Kartenzoom, Verschieben oder Zurücksetzen fehlgeschlagen.');
    writeFileSync(proof,JSON.stringify({window:true,liveMode:true,networkLines:8,demoSwitch:true,mapNavigation:true})+'\n');
    app.quit();
  }
}).catch(error=>{
  if(proof){writeFileSync(proof,JSON.stringify({error:String(error.message||error)})+'\n');app.quit();}
  else {dialog.showErrorBox('Linienlage Wien',String(error.message||error));app.quit();}
});
