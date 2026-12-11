import { stationIds } from './stations.mjs';
const allowed = new Set(stationIds.map(String));
const endpoint = 'https://www.wienerlinien.at/ogd_routing/XML_TRIP_REQUEST2';
const headers = {'Cache-Control':'no-store','X-Content-Type-Options':'nosniff'};
const cap = 600_000;
const vienna = new Intl.DateTimeFormat('en-GB',{timeZone:'Europe/Vienna',year:'numeric',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});

function error(status){return new Response(null,{status,headers});}

export function makeJourney(fetcher = fetch, now = Date.now) {
  const running=new Map(), latest=new Map(), starts=[];
  return async function journey(url) {
    const from=url.searchParams.get('from'), to=url.searchParams.get('to');
    if(url.searchParams.size!==2||from===to||!allowed.has(from)||!allowed.has(to))return error(400);
    const key=from+'/'+to;
    const time=now();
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
        const stamp=Object.fromEntries(vienna.formatToParts(time).map(x=>[x.type,x.value]));
        const q=new URL(endpoint);
        q.search=new URLSearchParams({language:'de',type_origin:'stopID',name_origin:from,
          type_destination:'stopID',name_destination:to,itdDate:stamp.year+stamp.month+stamp.day,
          itdTime:stamp.hour+':'+stamp.minute,itdTripDateTimeDepArr:'dep',calcNumberOfTrips:'3',useRealtime:'1',
          coordOutputFormat:'WGS84[DD.ddddd]',coordListOutputFormat:'list'});
        const r=await fetcher(q,{redirect:'error',signal:AbortSignal.timeout(8500),headers:{Accept:'application/xml, text/xml'}});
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
        if(begin<0||end<0||!/<itdRoute(?:\s|>)/.test(doc.slice(begin,end))){
          return /<itdMessage[^>]+type="error"/i.test(doc) ? error(502) : error(404);
        }
        // Keep only the route payload; discard the provider's session and request metadata.
        const xml=doc.slice(begin,end+'</itdRouteList>'.length);
        latest.set(key,{at:now(),xml});
        return new Response(xml,{headers:{...headers,'Content-Type':'application/xml; charset=utf-8'}});
      }catch{return error(502);}
    })();
    running.set(key,task);
    try{return (await task).clone();} finally{running.delete(key);}
  };
}
