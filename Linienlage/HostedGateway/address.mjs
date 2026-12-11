const upstream = 'https://data.wien.gv.at/daten/OGDAddressService.svc/GetAddressInfo';
const headers = {'Cache-Control':'no-store','X-Content-Type-Options':'nosniff'};
const pointCrs='EPSG:4326';
const maxBody=512, maxReply=180_000;
const error=status=>new Response(null,{status,headers});

async function boundedJson(message,limit){
  if(!message.body||Number(message.headers.get('Content-Length'))>limit)throw new Error('Unsupported body');
  const reader=message.body.getReader(), decoder=new TextDecoder('utf-8',{fatal:true});
  let text='',length=0;
  try {
    for(;;){
      const {done,value}=await reader.read();
      if(done){text+=decoder.decode();break;}
      length+=value.byteLength;
      if(length>limit){await reader.cancel();throw new Error('Body too large');}
      text+=decoder.decode(value,{stream:true});
    }
    return JSON.parse(text);
  } finally {reader.releaseLock();}
}

const tidy=s=>typeof s==='string'?s.normalize('NFC').trim().replace(/ +/g,' '):'';
const printable=s=>s.length>0&&s.length<=120&&!/[\p{C}<>]/u.test(s);
function normalizeResult(data){
  if(data?.type!=='FeatureCollection'||data.crs?.properties?.name!==pointCrs||!Array.isArray(data.features))
    throw new Error('Unexpected public geo data');
  const choices=[], seen=new Set();
  for(const item of data.features.slice(0,250)){
    const p=item?.properties, coords=item?.geometry?.coordinates;
    if(!Array.isArray(coords)||coords.length!==2)continue;
    const [lon,lat]=coords;
    if(item?.type!=='Feature'||item.geometry?.type!=='Point'||!p||
      p.Municipality!=='Wien'||!['AUT','AT'].includes(p.CountryCode)||
      !Number.isFinite(lon)||!Number.isFinite(lat)||lon<16.15||lon>16.60||lat<48.10||lat>48.34)continue;
    const label=tidy(p.Adresse);
    const numbers=String(p.Bezirk??'').split(',').map(s=>s.trim());
    const names=tidy(p.MunicipalitySubdivision).split(',').map(tidy);
    if(!printable(label)||numbers.length!==names.length||numbers.length>4||
      numbers.some(n=>!/^(?:[1-9]|1[0-9]|2[0-3])$/.test(n))||names.some(n=>!printable(n)))continue;
    const district=numbers.map((n,i)=>`${n}. Bezirk · ${names[i]}`).join(' / ');
    const value=`${lon.toFixed(6)}:${lat.toFixed(6)}:WGS84`;
    const key=`${label}|${district}|${value}`;
    if(seen.has(key))continue;
    seen.add(key);
    choices.push({label,district,point:{type:'coord',value}});
    if(choices.length===8)break;
  }
  return choices;
}

export function makeAddress(fetcher=fetch,now=Date.now){
  const starts=[];
  let active=0;
  return async function address(request){
    if(new URL(request.url).search||!/^application\/json(?:;|$)/i.test(request.headers.get('Content-Type')||''))return error(400);
    let query;
    try{
      const data=await boundedJson(request,maxBody);
      if(!data||Object.keys(data).length!==1)return error(400);
      query=tidy(data.query);
    }catch{return error(400);}
    if(query.length<3||query.length>90||!/^[-\p{L}\p{M}\p{N} ,.'’/()&–]+$/u.test(query)||!/[\p{L}]/u.test(query))return error(400);

    const time=now();
    while(starts.length&&starts[0]<=time-60000)starts.shift();
    if(starts.length>=60||active>=4)return error(429);
    starts.push(time);active++;
    try{
      const url=new URL(upstream);
      url.search=new URLSearchParams({Address:query,crs:pointCrs});
      const result=await fetcher(url,{redirect:'manual',signal:AbortSignal.timeout(6000),
        headers:{Accept:'application/json','Cache-Control':'no-cache'}});
      if(!result.ok||!/(?:application\/json|application\/geo\+json)(?:;|$)/i.test(result.headers.get('Content-Type')||''))
        return error(502);
      return Response.json({choices:normalizeResult(await boundedJson(result,maxReply))},{headers});
    }catch{return error(502);}
    finally{active--;}
  };
}
