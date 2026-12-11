import gateway from './worker.mjs';
import { makeJourney } from './journey.mjs';
import { makeAddress } from './address.mjs';
const journey = makeJourney();

export function makeWeb(transit = gateway.fetch, address = makeAddress()) {
  return async function web(request, env) {
    const url = new URL(request.url);
    if(!url.pathname.startsWith('/api/')) return env.ASSETS.fetch(request);
    const origin=request.headers.get('Origin');
    if(origin!==null&&origin!==url.origin) return new Response(null,{status:403,headers:{'Cache-Control':'no-store'}});
    if(url.pathname==='/api/address'){
      if(request.method==='POST')return address(request);
      return new Response(null,{status:405,headers:{'Allow':'POST','Cache-Control':'no-store'}});
    }
    if(request.method==='POST'&&url.pathname==='/api/journey')return journey(url,request);
    if(request.method!=='GET') return new Response(null,{status:405,headers:{'Allow':'GET','Cache-Control':'no-store'}});
    if(url.pathname==='/api/config'&&!url.search) return Response.json({live:true,desktop:false,journeys:true},
      {headers:{'Cache-Control':'no-store','X-Content-Type-Options':'nosniff'}});
    // This web app serves its own live API. The upstream gateway's previous
    // ChatGPT browser-origin rule is never used for this deployment.
    if(url.pathname==='/api/journey')return journey(url);
    const headers=new Headers(request.headers);
    headers.delete('Origin');
    return transit(new Request(request,{headers}));
  }
}
export default {fetch:makeWeb()};
