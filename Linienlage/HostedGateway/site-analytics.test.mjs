import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const src = readFileSync(new URL("../Client/wwwroot/site-analytics.js", import.meta.url), "utf8");
const fixture = ({origin = "https://linienlage.jnstbr.com", referrer = "", navigator = {},
  windowPrivacy = {}, owner = { owner: true }, ok = true, rejected = false} = {}) => {
  const calls = [];
  const window = {location:{origin}, ...windowPrivacy};
  vm.runInNewContext(src, {window, navigator, document:{referrer}, URL,
    fetch: async (url, init) => {
      calls.push({url, init});
      if(rejected) throw Error("offline");
      return {ok, json:async()=>owner};
    }});
  return {api:window.linienlageAnalytics,calls};
};
const event = call => JSON.parse(call.init.body);

test("only fixed broad view labels are emitted, once per actual transition", () => {
  const {api,calls}=fixture({
    referrer:"https://www.google.at/search?q=home%20address",
    navigator:{userAgent:"Mobile/abc iPhone private device model"}});
  for(const name of ["journey","journey","departures","departures",
    "Route?from=PrivateAddress", "alerts", "plans", "plans", "journey"]) api.record(name);
  assert.deepEqual(calls.map(event),[
    {view:"journey",referrer:"search",device:"mobile"},
    {view:"departures",referrer:"internal",device:"mobile"},
    {view:"alerts",referrer:"internal",device:"mobile"},
    {view:"plans",referrer:"internal",device:"mobile"},
    {view:"journey",referrer:"internal",device:"mobile"}
  ]);
  assert.ok(calls.every(({url,init})=>url==="https://vinyl.jnstbr.com/api/analytics/view" &&
    init.method==="POST" && init.credentials==="omit" &&
    init.referrerPolicy==="no-referrer" && init.headers["Content-Type"]==="text/plain;charset=UTF-8" &&
    !("keepalive" in init)));
});

test("desktop/local, preview and lookalike domains never contact either endpoint",async()=>{
  for(const origin of ["http://localhost:5201","https://linienlage.jnstbr.com.example",
    "https://linienlage.jnstbr.com:8443","http://linienlage.jnstbr.com",
    "https://linienlage-wien-web.workers.dev"]){
    const {api,calls}=fixture({origin});
    api.record("journey"); assert.equal(await api.isOwner(),false);
    assert.deepEqual(calls,[]);
  }
});

test("Do Not Track and Global Privacy Control disable statistics",()=>{
  for(const settings of [{navigator:{doNotTrack:"1"}},{navigator:{globalPrivacyControl:true}},
    {navigator:{msDoNotTrack:"yes"}},{windowPrivacy:{doNotTrack:"1"}}]){
    const {api,calls}=fixture(settings);
    api.record("journey");api.record("departures");
    assert.deepEqual(calls,[]);
  }
});

test("source is a category, not a raw URL or lookalike domain",()=>{
  for(const [referrer,expected] of [
    ["","direct"],["https://www.jnstbr.com/private?q=x#token","internal"],
    ["https://google.com/private?email=x","search"],["https://google.com.example.org","external"],
    ["https://m.instagram.com/private?q=x","social"],["https://unrelated.example/private?secret=x","external"],
    ["malformed?private","external"]]){
      const {api,calls}=fixture({referrer});
      api.record("journey");
      assert.deepEqual(event(calls[0]),{view:"journey",referrer:expected,device:"unknown"});
    }
});

test("device class only",()=>{
  for(const [userAgent,device] of [
    ["Mozilla Windows NT 10.0 model ABC","desktop"],["Android 16 Tablet secret","tablet"],
    ["Android 16 Mobile private-phone","mobile"],["iPad private serial","tablet"],
    ["Some unknown model","unknown"]]){
      const {api,calls}=fixture({navigator:{userAgent}});
      api.record("journey");
      assert.deepEqual(event(calls[0]),{view:"journey",referrer:"direct",device});
    }
});

test("owner menu uses a distinct credentialed read, fails closed",async()=>{
  for(const [options,expected] of [
    [{owner:{owner:true}},true],[{owner:{owner:false}},false],[{owner:{owner:"true"}},false],
    [{owner:{}},false],[{owner:null},false],[{owner:{owner:true},ok:false},false],
    [{rejected:true},false]]){
    const {api,calls}=fixture(options);
    assert.equal(await api.isOwner(),expected);
    assert.equal(calls.length,1);
    assert.equal(calls[0].url,"https://vinyl.jnstbr.com/api/analytics/owner");
    assert.equal(calls[0].init.credentials,"include");
    assert.equal(calls[0].init.method,"GET");
    assert.equal(calls[0].init.referrerPolicy,"no-referrer");
    assert.equal(calls[0].init.redirect,"error");
    assert.equal(calls[0].init.body,undefined);
  }
});

test("collector outage is not a UI error and does not retry duplicate renders", async()=>{
  const {api,calls}=fixture({rejected:true});
  assert.doesNotThrow(()=>api.record("journey"));
  api.record("journey");
  await new Promise(resolve=>setImmediate(resolve));
  assert.equal(calls.length,1);
});
