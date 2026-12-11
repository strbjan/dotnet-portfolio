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
  assert.equal(url.searchParams.get('coordListOutputFormat'),'string');
  assert.equal(url.searchParams.get('itdDate'),'20261212');
  assert.equal(url.searchParams.get('itdTime'),'00:30');
  assert.equal(opts.redirect,'manual');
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

const addressRequest=(from,to,departure=null)=>new Request('https://x.test/api/journey',{
 method:'POST', headers:{'Content-Type':'application/json'},
 body:JSON.stringify({from,to,departure})
});
const endpointXml=(usage,state,entry)=>`<itdOdv usage="${usage}"><itdOdvName state="${state}">${entry}<odvNameInput>discard raw address</odvNameInput></itdOdvName></itdOdv>`;
const mixed='<itdRequest clientIP="private" sessionID="do-not-forward"><itdTripRequest>'+
 endpointXml('origin','identified','<odvNameElem anyType="singlehouse">Wien, Kärntner Straße 1</odvNameElem>')+
 endpointXml('destination','list','<odvNameElem anyType="singlehouse">Wien, Mariahilfer Straße 45/1</odvNameElem>')+
 '</itdTripRequest></itdRequest>';
test('submits Vienna house-number and street lookups only to EFA; returns choices, not request metadata; never caches street searches',async()=>{
 let calls=0;
 const run=makeJourney(async url=>{
  calls++;
  assert.equal(url.searchParams.get('type_origin'),'any');
  assert.equal(url.searchParams.get('name_origin'),'Kärntner Straße 1, 1010 Wien');
  assert.equal(url.searchParams.get('place_origin'),'Wien');
  assert.equal(url.searchParams.get('anyObjFilter_origin'),'8');
  assert.equal(url.searchParams.get('anyObjFilter_destination'),'38');
  assert.equal(url.searchParams.get('itdDate'),'20261214');
  assert.equal(url.searchParams.get('itdTime'),'08:25');
  return fixture(mixed);
 },()=>Date.parse('2026-12-11T13:00:00Z'));
 for(let i=0;i<2;i++){
  const req=addressRequest({type:'any',value:'Kärntner Straße 1, 1010 Wien'},{type:'any',value:'Mariahilfer Straße'},'2026-12-14T08:25');
  const res=await run(new URL(req.url),req);
  assert.equal(res.status,200);
  assert.equal(res.headers.get('Cache-Control'),'no-store');
  const body=await res.text();
  assert.match(body,/<endpoint usage="destination" state="list">/);
  assert.doesNotMatch(body,/clientIP|do-not-forward|discard raw address/);
 }
 assert.equal(calls,2);
});
test('rejects malformed, arbitrary, oversized and invalid scheduling inputs without contacting provider',async()=>{
 const run=makeJourney(async()=>{assert.fail('provider called')},()=>Date.parse('2026-12-11T13:00:00Z'));
 const to={type:'any',value:'Mariahilfer Straße 42'};
 for(const [from,dep] of [
  [{type:'any',value:'autumn@example.com'},null], [{type:'coord',value:'13.1:47.1:WGS84'},null],
  [{type:'any',value:'<svg>'},null], [{type:'any',value:'A'.repeat(130)},null],
  [{type:'any',value:'Kärntner Straße 1'},'2026-02-31T12:00'],[{type:'any',value:'Kärntner Straße 1'},'2026-12-31T12:00'],
  [{type:'any',value:'P'.repeat(1200)},null]
 ]){
  const req=addressRequest(from,to,dep);
  assert.equal((await run(new URL(req.url),req)).status,400);
 }
});

test('rejects upstream redirects without requesting their target',async()=>{
 let calls=0;
 const run=makeJourney(async(url,opts)=>{
  calls++;
  assert.equal(opts.redirect,'manual');
  return new Response(null,{status:302,headers:{Location:'https://example.test/other'}});
 });
 assert.equal((await run(request)).status,502);
 assert.equal(calls,1);
});
