import test from 'node:test';
import assert from 'node:assert/strict';
import { makeAddress } from './address.mjs';
import { makeWeb } from './web.mjs';
const request=query=>new Request('https://x.test/api/address',{
 method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({query})
});
const feature=(extra={},coords=[16.3882984137137,48.192567480088641])=>({
 type:'Feature',geometry:{type:'Point',coordinates:coords},properties:{
  Adresse:'Hohlweggasse 7',Bezirk:'3',MunicipalitySubdivision:'Landstraße',Municipality:'Wien',CountryCode:'AUT',ACD:'not returned',...extra
 }
});
const response=(features,crs='EPSG:4326')=>Response.json({type:'FeatureCollection',crs:{properties:{name:crs}},features});
test('queries only the canonical ViennaGIS HTTPS service, excludes non-Vienna features and returns the minimal contract',async()=>{
 let calls=0;
 const address=makeAddress(async(url,opts)=>{
  calls++;
  assert.equal(url.origin,'https://data.wien.gv.at');
  assert.equal(url.pathname,'/daten/OGDAddressService.svc/GetAddressInfo');
  assert.equal(url.searchParams.get('Address'),'Hohlw');
  assert.equal(url.searchParams.get('crs'),'EPSG:4326');
  assert.equal(opts.redirect,'manual');
  return response([feature({Municipality:'Mödling'}),feature({},[16.9,48.2]),feature({Bezirk:24}),feature(),feature()]);
 });
 for(let i=0;i<2;i++){
  const result=await address(request('Hohlw'));
  assert.equal(result.headers.get('Cache-Control'),'no-store');
  assert.deepEqual(await result.json(),{choices:[{label:'Hohlweggasse 7',district:'3. Bezirk · Landstraße',point:{type:'coord',value:'16.388298:48.192567:WGS84'}}]});
 }
 assert.equal(calls,2,'typed queries are not cached');
});
test('rejects short, malformed or oversized input without forwarding; refuses wrong geo CRS',async()=>{
 const assertNoFetch=makeAddress(()=>{assert.fail('provider called')});
 for(const query of ['Ho','a@example.org','<svg>','A'.repeat(100),'A'.repeat(600)]){
  assert.equal((await assertNoFetch(request(query))).status,400);
 }
 assert.equal((await makeAddress(()=>response([feature()],'EPSG:31256'))(request('Hohlw'))).status,502);
});
test('new endpoint is POST-only, independent of prior mutation restrictions, and rejects cross-origin',async()=>{
 const web=makeWeb(()=>{assert.fail('unrelated gateway called')},async()=>Response.json({choices:[]}));
 assert.equal((await web(request('Hohlw'),{})).status,200);
 assert.equal((await web(new Request('https://x.test/api/address'),{})).status,405);
 assert.equal((await web(new Request(request('Hohlw'),{headers:{Origin:'https://else.test'}}),{})).status,403);
});
test('keeps canonical streets spanning more than one verified district',async()=>{
 const city=feature({Adresse:'Favoritenstraße',Bezirk:'4, 10',MunicipalitySubdivision:'Wieden, Favoriten'});
 const answer=await (await makeAddress(()=>response([city]))(request('Favoritenstr'))).json();
 assert.equal(answer.choices[0].district,'4. Bezirk · Wieden / 10. Bezirk · Favoriten');
});
