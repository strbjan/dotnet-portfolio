const assert=require('node:assert/strict');
const {mkdtempSync,rmSync,readdirSync,readFileSync}=require('node:fs');
const {tmpdir}=require('node:os');
const {join}=require('node:path');
const {startBackend}=require('./host.cjs');

async function verify() {
  const temp=mkdtempSync(join(tmpdir(),'linienlage-verify-'));
  const api=startBackend(process.argv[2],temp);
  try {
    const origin=await api.ready;
    assert.equal((await fetch(origin+'/api/config')).status,401);
    const get=path=>api.forward(new Request('linienlage://app'+path));
    const config=await (await get('/api/config')).json();
    assert.deepEqual(config,{live:true,desktop:true});
    const cookie=await fetch(origin+'/api/config',{headers:{Cookie:'LinienlageSession='+api.token}});
    assert.equal(cookie.status,200);
    const root=await (await get('/')).text();
    const blazor=root.match(/<script src="(_framework\/blazor\.webassembly[^"]+)"/);
    assert.ok(blazor,'The bundled web root must include the Blazor boot loader.');
    const boot=await get('/'+blazor[1]);
    assert.match(boot.headers.get('content-type'),/javascript/);
    await boot.arrayBuffer();
    const framework=join(process.argv[2],'wwwroot','_framework');
    const dataFiles=readdirSync(framework).filter(file=>file.endsWith('.dat'));
    assert.ok(dataFiles.length,'The browser's ICU data must ship with the app.');
    for(const file of dataFiles) {
      const result=await get('/_framework/'+file);
      assert.equal(result.status,200);
      assert.equal(result.headers.get('content-type'),'application/octet-stream');
      assert.deepEqual(Buffer.from(await result.arrayBuffer()),readFileSync(join(framework,file)));
    }
    const net=await (await get('/data/network.json')).json();
    assert.equal(net.lines.length,8);
    assert.ok(net.stations.some(x=>x.id===60201320));
    const river=await get('/data/water.svg');
    assert.match(river.headers.get('content-type'),/svg/);
    assert.match(await river.text(),/DONAUKANAL/);
    const streets=await get('/data/streets.svg');
    assert.match(streets.headers.get('content-type'),/svg/);
    assert.ok((await streets.text()).length>100_000);
    const line=net.lines.find(x=>x.id==='U3');
    const watch=[{line:line.id,from:line.stops[0],to:line.stops[2]}];
    const headers={'X-Linienlage-Session':api.token,'Content-Type':'application/json'};
    const save=await fetch(origin+'/api/desktop/routes',{method:'PUT',headers,body:JSON.stringify(watch)});
    assert.equal(save.status,204);
    assert.deepEqual(await (await get('/api/desktop/routes')).json(),watch);
    assert.equal((await get('/api/departures/123')).status,404);
    assert.equal((await api.forward(new Request('linienlage://example.org/'))).status,404);
    const feed=await (await get('/api/alerts')).json();
    assert.ok(['live','stale','unavailable'].includes(feed.status));
    assert.ok(Array.isArray(feed.items));
    console.log(`Packaged server, private transport, Blazor boot and eight GTFS lines verified; upstream status: ${feed.status}.`);
  } finally {
    await api.stop();
    rmSync(temp,{recursive:true,force:true});
  }
}
verify().catch(e=>{console.error(e);process.exitCode=1;});
