import assert from 'node:assert/strict';
import test from 'node:test';
import {makeWeb} from './web.mjs';
test('serves static assets and same-origin live config; blocks cross-origin and mutations',async()=>{
 const web=makeWeb(async r=>{assert.equal(r.headers.get('Origin'),null);return Response.json({status:'live'});});
 const env={ASSETS:{fetch:async r=>new Response(new URL(r.url).pathname)}};
 assert.equal(await (await web(new Request('https://x.test/'),env)).text(),'/');
 assert.deepEqual(await (await web(new Request('https://x.test/api/config'),env)).json(),{live:true,desktop:false,journeys:true});
 const alerts=new Request('https://x.test/api/alerts',{headers:{Origin:'https://x.test'}});
 assert.equal((await web(alerts,env)).status,200);
 assert.equal((await web(new Request('https://x.test/api/alerts',{headers:{Origin:'https://other.test'}}),env)).status,403);
 assert.equal((await web(new Request('https://x.test/api/alerts',{method:'POST'}),env)).status,405);
});
