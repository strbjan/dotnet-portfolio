import { stationIds } from './stations.mjs';
const allowed = new Set(stationIds.map(String));
const endpoint = 'https://www.wienerlinien.at/ogd_routing/XML_TRIP_REQUEST2';
const headers = {'Cache-Control':'no-store','X-Content-Type-Options':'nosniff'};
const cap = 600_000;
const pointKind = new Set(['stopID','verifiedStop','any','coord']);
function point(p) {
  if(!p||Object.keys(p).length!==2||!pointKind.has(p.type)||typeof p.value!=='string')return null;
  const value=p.value.normalize('NFC').trim().replace(/ +/g,' ');
  if(p.type==='stopID') return allowed.has(value)?{type:p.type,value}:null;
  if(p.type==='verifiedStop')return /^6[0-9]{7}$/.test(value)?{type:'stopID',value}:null;
  if(p.type==='coord'){
    const m=/^(16\.\d{4,7}):(48\.\d{4,7}):WGS84$/.exec(value);
    return m&&+m[1]>=16.15&&+m[1]<=16.60&&+m[2]>=48.10&&+m[2]<=48.34?{type:p.type,value}:null;
  }
  if(value.length<2||value.length>100||!/^[\p{L}\p{M}\p{N} ,.'’/()&–-]+$/u.test(value)||!/[\p{L}]/u.test(value))return null;
  // A specific house number must not resolve to the similarly named stop.
  const mask=/[\p{L}.)] +\d[\d\p{L}/–-]*(?:$|[ ,])|[\p{L}]\s+\d[\d\p{L}/–-]*[ ,]+\d{4}(?:$|[ ,])/u.test(value)?'8':'38';
  return {type:p.type,value,mask};
}

async function postPoints(request){
  if(!/^application\/json(?:$|;)/i.test(request.headers.get('Content-Type')||'')||
    Number(request.headers.get('Content-Length'))>1024||!request.body)return null;
  const reader=request.body.getReader();
  try{
    const decoder=new TextDecoder('utf-8',{fatal:true});
    let raw='',size=0;
    for(;;){
      const {done,value}=await reader.read();
      if(done){raw+=decoder.decode();break;}
      size+=value.byteLength;
      if(size>1024){await reader.cancel();return null;}
      raw+=decoder.decode(value,{stream:true});
    }
    const p=JSON.parse(raw);
    if(!p||Object.keys(p).some(k=>!['from','to','departure'].includes(k))||Object.keys(p).length<2)return null;
    return [point(p.from),point(p.to),Object.hasOwn(p,'departure')?p.departure:null];
  }catch{return null;}
  finally{reader.releaseLock();}
}

const vienna = new Intl.DateTimeFormat('en-GB',{timeZone:'Europe/Vienna',year:'numeric',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});

function error(status){return new Response(null,{status,headers});}

export function makeJourney(fetcher = fetch, now = Date.now) {
  const running=new Map(), latest=new Map(), starts=[];
  return async function journey(url,request) {
    const post=request?.method==='POST';
    const pair=post?(url.search?null:await postPoints(request)):url.searchParams.size===2?
      [point({type:'stopID',value:url.searchParams.get('from')}),point({type:'stopID',value:url.searchParams.get('to')})]:null;
    const [from,to,requested=null]=pair??[];
    const time=now();
    const stamp=Object.fromEntries(vienna.formatToParts(time).map(x=>[x.type,x.value]));
    const current=`${stamp.year}-${stamp.month}-${stamp.day}T${stamp.hour}:${stamp.minute}`;
    let when=current;
    if(requested!==null){
      if(typeof requested!=='string'||!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(requested))return error(400);
      const local=Date.parse(requested+'Z');
      if(!Number.isFinite(local)||new Date(local).toISOString().slice(0,16)!==requested||
          local<Date.parse(current+'Z')-120000||local>Date.parse(current+'Z')+7*86400000)return error(400);
      when=requested<current?current:requested;
    }
    if(!from||!to||from.type===to.type&&from.value.toLowerCase()===to.value.toLowerCase())return error(400);
    // Retain short-lived de-duplication only for public station IDs. No address caching.
    const retain=!post;
    const key=retain?from.value+'/'+to.value:Symbol();

    for(const [k,v] of latest) if(time-v.at>20000)latest.delete(k);
    const hit=latest.get(key);
    if(hit)return new Response(hit.xml,{headers:{...headers,'Content-Type':'application/xml; charset=utf-8'}});
    if(running.has(key)){
      const r=await running.get(key); return r.clone();
    }
    while(starts.length&&starts[0]<=time-60000)starts.shift();
    if(starts.length>=12||running.size>=3)return error(429);
    starts.push(time);
    const task=(async()=>{
      try{
        const q=new URL(endpoint);
        q.search=new URLSearchParams({language:'de',locationServerActive:'1',type_origin:from.type,name_origin:from.value,
          type_destination:to.type,name_destination:to.value,itdDate:when.slice(0,10).replace(/-/g,""),
          itdTime:when.slice(11),itdTripDateTimeDepArr:'dep',calcNumberOfTrips:'3',useRealtime:'1',
          coordOutputFormat:'WGS84[DD.ddddd]',coordListOutputFormat:'string'});
        if(from.type==='any'){q.searchParams.set('place_origin','Wien');q.searchParams.set('anyObjFilter_origin',from.mask);}
        if(to.type==='any'){q.searchParams.set('place_destination','Wien');q.searchParams.set('anyObjFilter_destination',to.mask);}
        // Reject redirects explicitly: Workers with this compatibility date do not support redirect:'error'.
        const r=await fetcher(q,{redirect:'manual',signal:AbortSignal.timeout(8500),headers:{Accept:'application/xml, text/xml'}});
        if(!r.ok||!r.body||!/(text|application)\/xml/i.test(r.headers.get('content-type')||'')||Number(r.headers.get('content-length'))>cap)return error(502);
        const decoder=new TextDecoder('utf-8',{fatal:true});
        const reader=r.body.getReader();
        let size=0, doc='';
        try{
          for(;;){
            const {done,value}=await reader.read();
            if(done){doc+=decoder.decode();break;}
            size+=value.byteLength;
            if(size>cap){await reader.cancel();return error(502);}
            doc+=decoder.decode(value,{stream:true});
          }
        }finally{reader.releaseLock();}
        if(/<!\s*(DOCTYPE|ENTITY)/i.test(doc)||!/<itdRequest(?:\s|>)/.test(doc)||!/<itdTripRequest(?:\s|>)/.test(doc))return error(502);
        const begin=doc.indexOf('<itdRouteList>');
        const end=doc.indexOf('</itdRouteList>',begin);
        if(!post&&(begin<0||end<0||!/<itdRoute(?:\s|>)/.test(doc.slice(begin,end)))){
          return /<itdMessage[^>]+type="error"/i.test(doc) ? error(502) : error(404);
        }
        // Keep only the route payload; discard the provider's session and request metadata.
        const route=begin>=0&&end>=0?doc.slice(begin,end+'</itdRouteList>'.length):'';
        let xml=route;
        if(post){
          const endpoints=[];
          for(const node of doc.matchAll(/<itdOdv\b([^>]*)>[\s\S]*?<\/itdOdv>/g)){
            const use=/\busage="(origin|destination)"/.exec(node[1])?.[1];
            if(!use||endpoints.some(x=>x.startsWith(`<endpoint usage="${use}"`)))continue;
            const name=/<itdOdvName\b([^>]*)>([\s\S]*?)<\/itdOdvName>/.exec(node[0]);
            const state=/\bstate="(identified|list|notidentified|empty)"/.exec(name?.[1]??'')?.[1]??'empty';
            const elems=[...(name?.[2]??'').matchAll(/<odvNameElem\b[^>]*>[^<]*<\/odvNameElem>/g)].slice(0,30).map(x=>x[0]).join('');
            endpoints.push(`<endpoint usage="${use}" state="${state}">${elems}</endpoint>`);
          }
          if(endpoints.length!==2&&!route)return error(/<itdMessage[^>]+type="error"/i.test(doc)?502:404);
          xml='<journeyResponse>'+endpoints.join('')+route+'</journeyResponse>';
        }
        if(retain)latest.set(key,{at:now(),xml});
        return new Response(xml,{headers:{...headers,'Content-Type':'application/xml; charset=utf-8'}});
      }catch{return error(502);}
    })();
    running.set(key,task);
    try{return (await task).clone();} finally{running.delete(key);}
  };
}
