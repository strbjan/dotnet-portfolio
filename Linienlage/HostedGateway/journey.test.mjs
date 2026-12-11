import test from 'node:test';
import assert from 'node:assert/strict';
import { makeJourney } from './journey.mjs';

const request = new URL('https://x.test/api/journey?from=60201198&to=60201468');
const xml='<itdRequest clientIP="private"><itdTripRequest><itdRouteList><itdRoute active="1"/></itdRouteList></itdTripRequest></itdRequest>';
const fixture=(t=xml)=>new Response(t,{headers:{'Content-Type':'text/xml'}});
test('queries only the official Vienna endpoint and returns route data without provider request metadata',async ()=>{
 let calls=0;
 const run=makeJourney(async (url,opts)=>{
  calls++;
  assert.equal(url.origin,'https://www.wienerlinien.at');
  assert.equal(url.pathname,'/ogd_routing/XML_TRIP_REQUEST2');
  assert.equal(url.searchParams.get('name_origin'),'60201198');
  assert.equal(url.searchParams.get('itdDate'),'20261212');
  assert.equal(url.searchParams.get('itdTime'),'00:30');
  assert.equal(opts.redirect,'error');
  return fixture();
 },()=>Date.parse('2026-12-11T23:30:00Z'));
 const res=await Promise.all([run(request),run(request),run(request)]);
 assert.equal(calls,1);
 for(const r of res){assert.equal(r.status,200);assert.equal(await r.text(),'<itdRouteList><itdRoute active="1"/></itdRouteList>');}
 assert.equal((await run(request)).status,200);
 assert.equal(calls,1);
});
test('rejects unknown, duplicate, or arbitrary query inputs before fetching', async ()=>{
 const run=makeJourney(async()=>{throw Error('must not fetch')});
 for(const query of ['from=60201198&to=000','from=60201198&to=60201198','from=60201198&to=60201468&more=1']){
  assert.equal((await run(new URL('https://x.test/api/journey?'+query))).status,400);
 }
});
test('distinguishes no route from provider errors, HTML, and unsafe or oversized XML', async ()=>{
 for(const [payload,status] of [
  ['<itdRequest><itdTripRequest><itdRouteList /></itdTripRequest></itdRequest>',404],
  ['<html>invalid</html>',502],['<!DOCTYPE a>'+xml,502],['x'.repeat(600001),502],
  ['<itdRequest><itdTripRequest><itdMessage type="error"/></itdTripRequest></itdRequest>',502]]){
   assert.equal((await makeJourney(async()=>fixture(payload))(request)).status,status);
 }
});
