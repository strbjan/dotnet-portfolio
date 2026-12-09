const {app,BrowserWindow,dialog,protocol,session,shell}=require('electron');
const {join,resolve}=require('node:path');
const {existsSync,mkdtempSync,writeFileSync}=require('node:fs');
const {tmpdir}=require('node:os');
const {startBackend}=require('./host.cjs');

const HOME='linienlage://app/';
const allowedSources=new Set([
  'https://www.data.gv.at/katalog/dataset/cfba4373-a654-3e0b-80f8-348738169f95',
  'https://www.data.gv.at/datasets/ac4c2ac5-6be4-4471-bbf4-f09228f5db04?locale=de',
  'https://www.data.gv.at/katalog/datasets/ac478f32-3e3b-4c04-bc7d-aa75069b6367',
  'https://www.data.gv.at/katalog/datasets/80dd5f90-8ed9-49b8-9b6e-d3c40eb46023'
]);
const proofArg=process.argv.find(a=>a.startsWith('--verify-ui='));
const proof=proofArg?resolve(proofArg.slice('--verify-ui='.length)):null;
app.setName('Linienlage Wien');
if(proof)app.setPath('userData',mkdtempSync(join(tmpdir(),'linienlage-ui-test-')));
protocol.registerSchemesAsPrivileged([{scheme:'linienlage',privileges:{standard:true,secure:true,supportFetchAPI:true,corsEnabled:true}}]);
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
  await backend.ready;
  await protocol.handle('linienlage',request=>backend.forward(request).catch(()=>new Response('Lokaler Dienst nicht erreichbar',{status:503})));
  session.defaultSession.setPermissionRequestHandler((_wc,_permission,answer)=>answer(false));
  session.defaultSession.setPermissionCheckHandler(()=>false);
  window=new BrowserWindow({title:'Linienlage Wien',width:1360,height:940,minWidth:650,minHeight:520,
    show:false,backgroundColor:'#0e1916',autoHideMenuBar:true,
    webPreferences:{sandbox:true,contextIsolation:true,nodeIntegration:false,webviewTag:false,devTools:false}});
  const externally=(url)=>{if(allowedSources.has(url))void shell.openExternal(url);};
  window.webContents.setWindowOpenHandler(({url})=>{externally(url);return {action:'deny'};});
  window.webContents.on('will-navigate',(e,url)=>{
    if(url!==HOME){e.preventDefault();externally(url);}
  });
  window.webContents.on('will-attach-webview',e=>e.preventDefault());
  if(!proof)window.once('ready-to-show',()=>window.show());
  await window.loadURL(HOME);
  if(proof) {
    const until=async (expr)=>{
      const expires=Date.now()+25000;
      do {
        if(await window.webContents.executeJavaScript(expr))return;
        await new Promise(done=>setTimeout(done,150));
      } while(Date.now()<expires);
      throw new Error('Das verpackte App-Fenster wurde nicht vollständig geladen.');
    };
    await until(`document.querySelectorAll('svg.map .track').length===8 &&
      [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Demo öffnen'&&!b.disabled)`);
    await window.webContents.executeJavaScript(`[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Demo öffnen').click()`);
    await until(`[...document.querySelectorAll('button.alert-item')].some(b=>b.textContent.includes('U3: Betriebsstörung'))`);
    writeFileSync(proof,JSON.stringify({window:true,liveMode:true,networkLines:8,demoSwitch:true})+'\n');
    app.quit();
  }
}).catch(error=>{
  if(proof){writeFileSync(proof,JSON.stringify({error:String(error.message||error)})+'\n');app.quit();}
  else {dialog.showErrorBox('Linienlage Wien',String(error.message||error));app.quit();}
});
