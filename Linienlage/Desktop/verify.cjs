const assert=require('node:assert/strict');
const {mkdtempSync,rmSync}=require('node:fs');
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
    const root=await (await get('/')).text();
    const blazor=root.match(/<script src="(_framework\/blazor\.webassembly[^"]+)"/);
    assert.ok(blazor,'The bundled web root must include the Blazor boot loader.');
    const boot=await get('/'+blazor[1]);
    assert.match(boot.headers.get('content-type'),/javascript/);
    await boot.arrayBuffer();
    const net=await (await get('/data/network.json')).json();
    assert.equal(net.lines.length,8);
    assert.ok(net.stations.some(x=>x.id===60201320));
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
