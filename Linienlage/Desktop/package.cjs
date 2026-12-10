const assert=require('node:assert/strict');
const fs=require('node:fs');
const {join,resolve}=require('node:path');
const {tmpdir}=require('node:os');
const {execFileSync}=require('node:child_process');

const project=resolve(__dirname,'..');
const out=resolve(process.argv[2]||'desktop-dist');
const work=fs.mkdtempSync(join(tmpdir(),'linienlage-package-'));
function run(command,args,extra={}) {
  execFileSync(command,args,{cwd:project,stdio:'inherit',timeout:300000,...extra});
}
function quick(file,args,extra={}) {
  run(file,args,{timeout:85000,...extra});
}
async function main(){
  const platform=process.platform, arch=process.arch;
  assert.ok(platform==='darwin'||platform==='win32','Build release packages on macOS or Windows.');
  assert.ok(arch==='x64'||(arch==='arm64'&&platform==='darwin'));
  fs.mkdirSync(out,{recursive:true});
  const rid=(platform==='darwin'?'osx':'win')+'-'+arch;
  const client=join(work,'client'), backend=join(work,'backend'), packed=join(work,'electron');
  run('dotnet',['publish',join(project,'Client/Linienlage.Client.csproj'),'-c','Release','-o',client]);
  run('dotnet',['publish',join(project,'Server/Linienlage.Server.csproj'),'-c','Release','-r',rid,'--self-contained','true','-o',backend]);
  fs.cpSync(join(client,'wwwroot'),join(backend,'wwwroot'),{recursive:true});
  for(const name of fs.readdirSync(backend))if(name.endsWith('.pdb'))fs.rmSync(join(backend,name));
  const icon=platform==='darwin'?join(work,'Linienlage.icns'):join(__dirname,'icon.ico');
  if(platform==='darwin'){
    const set=join(work,'Linienlage.iconset');
    fs.mkdirSync(set);
    for(const n of [16,32,128,256,512])for(const scale of [1,2])
      run('sips',['-z',String(n*scale),String(n*scale),join(__dirname,'icon.png'),'--out',join(set,`icon_${n}x${n}${scale===2?'@2x':''}.png`)],{stdio:'ignore'});
    run('iconutil',['--convert','icns','--output',icon,set]);
  }
  const {packager}=await import('@electron/packager');
  const [packageDir]=await packager({
    dir:__dirname,platform,arch,name:'Linienlage Wien',executableName:'LinienlageWien',
    appBundleId:'at.strbjan.linienlage',appVersion:'1.0.0',buildVersion:'1.0.0',electronVersion:'45.7.0',
    out:packed,asar:true,extraResource:[backend],icon,prune:true,
    ignore:[/^\/node_modules(?:\/|$)/,/^\/\.build(?:\/|$)/,/^\/(package|verify)\.cjs$/,/^\/icon\.(png|ico)$/]
  });
  const result=join(work,'verified-ui.json');
  function verify(appBinary,backendAt) {
    quick(process.execPath,[join(__dirname,'verify.cjs'),backendAt]);
    quick(appBinary,[`--verify-ui=${result}`],{stdio:'ignore'});
    const proof=JSON.parse(fs.readFileSync(result,'utf8'));
    assert.deepEqual(proof,{window:true,liveMode:true,networkLines:8,demoSwitch:true,mapNavigation:true});
    console.log('Packaged app window, live mode, demo switch and map navigation verified.');
  }
  if(platform==='darwin'){
    const app='Linienlage Wien.app';
    const stage=join(work,'stage'),mount=join(work,'mount');
    fs.mkdirSync(stage);fs.mkdirSync(mount);
    fs.renameSync(join(packageDir,app),join(stage,app));
    const appPath=join(stage,app);
    run('codesign',['--force','--deep','--sign','-',appPath]);
    run('codesign',['--verify','--deep','--strict',appPath]);
    fs.symlinkSync('/Applications',join(stage,'Applications'));
    const dmg=join(out,`Linienlage-Wien-macOS-${arch==='arm64'?'AppleSilicon':'Intel'}.dmg`);
    run('hdiutil',['create','-quiet','-volname','Linienlage Wien','-srcfolder',stage,'-format','UDZO',dmg]);
    run('hdiutil',['attach',dmg,'-readonly','-nobrowse','-mountpoint',mount,'-quiet']);
    try{
      const path=join(mount,app);
      run('codesign',['--verify','--deep','--strict',path]);
      verify(join(path,'Contents','MacOS','LinienlageWien'),join(path,'Contents','Resources','backend'));
    }finally{run('hdiutil',['detach',mount,'-quiet']);}
  } else {
    const stage=join(work,'stage');
    fs.mkdirSync(stage);
    const folder=join(stage,'Linienlage Wien');
    fs.renameSync(packageDir,folder);
    fs.writeFileSync(join(folder,'START HIER.txt'),
      'Den ZIP-Ordner vollständig entpacken und danach LinienlageWien.exe öffnen. Keine .NET-Installation nötig.\r\n');
    const zip=join(out,'Linienlage-Wien-Windows-x64.zip'),extract=join(work,'extract');
    const env={...process.env,LD_SOURCE:folder,LD_ZIP:zip,LD_EXTRACT:extract};
    run('pwsh',['-NoProfile','-Command',
      "Compress-Archive -LiteralPath $env:LD_SOURCE -DestinationPath $env:LD_ZIP -CompressionLevel Optimal; if (!$?) { exit 1 }; Expand-Archive -LiteralPath $env:LD_ZIP -DestinationPath $env:LD_EXTRACT; if (!$?) { exit 1 }"],{env});
    const extracted=join(extract,'Linienlage Wien');
    verify(join(extracted,'LinienlageWien.exe'),join(extracted,'resources','backend'));
  }
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(()=>fs.rmSync(work,{force:true,recursive:true,maxRetries:3}));
