import { stationIds } from './stations.mjs';
import { fetchAlternative, alternativeSource } from './alt-gtfs.mjs';

export const siteOrigin = 'https://linienlage-wien.aloftlotus16.chatgpt.site';
const provider = 'https://www.wienerlinien.at/ogd_realtime/';
const limit = 2_000_000;
const freshFor = 35_000;
const knownStations = new Set(stationIds.map(String));
const text = (value) => typeof value === 'string' ? value : '';
const rows = (value) => Array.isArray(value) ? value : [];
const usable = (value) => text(value).trim().length > 0;
const unavailable = { status: 'unavailable', fetchedAt: null, items: [],
  note: 'Aktuell kein verwertbarer Stand vom Datenanbieter.' };
const paused = 'Letzter Abruf fehlgeschlagen oder pausiert. Das ist kein Echtzeitstand.';

function dataArray(body, field) {
  const code = body?.message?.messageCode;
  const data = body?.data;
  if ((Number.isInteger(code) && code !== 1) || !data || !Array.isArray(data[field]))
    throw new Error('Unexpected Wiener Linien API response');
  return data;
}

function time(value) {
  if (!usable(value)) return null;
  const date = Date.parse(value.replace(/([+-]\d\d)(\d\d)$/, '$1:$2'));
  return Number.isFinite(date) ? new Date(date).toISOString() : null;
}

export function alerts(body, now) {
  const data = dataArray(body, 'trafficInfos');
  const categories = new Map(), seen = new Set(), result = [];
  for (const cat of rows(data.trafficInfoCategories)) {
    if (Number.isInteger(cat?.id) && !categories.has(cat.id)) categories.set(cat.id, text(cat.name));
  }
  for (const item of data.trafficInfos) {
    const id = text(item?.name);
    const title = text(item?.title);
    const ends = time(item?.time?.end);
    if (!usable(id) || !usable(title) || (ends && Date.parse(ends) <= now) || seen.has(id)) continue;
    const lines = [], seenLines = new Set();
    for (const line of rows(item.relatedLines)) {
      if (!text(line) || seenLines.has(line.toUpperCase())) continue;
      seenLines.add(line.toUpperCase());
      lines.push(line);
    }
    const station = item.attributes?.station;
    seen.add(id);
    result.push({ id, title,
      detail: [item.description, item.attributes?.reason].filter(usable).join(' · '),
      category: categories.get(item.refTrafficInfoCategoryId) ?? 'hinweis', lines,
      station: usable(station) ? station : null, starts: time(item.time?.start), ends });
  }
  return result.sort((a, b) =>
    Number(a.category === 'aufzugsinfo') - Number(b.category === 'aufzugsinfo') ||
    Number(Date.parse(a.starts) > now) - Number(Date.parse(b.starts) > now)).slice(0, 120);
}

export function departures(body, now) {
  const data = dataArray(body, 'monitors');
  const seen = new Set(), result = [];
  for (const stop of data.monitors) {
    for (const route of rows(stop?.lines)) {
      const line = text(route?.name), direction = text(route?.towards);
      if (!usable(line)) continue;
      for (const row of rows(route?.departures?.departure)) {
        const planned = time(row?.departureTime?.timePlanned), realtime = time(row?.departureTime?.timeReal);
        const date = Date.parse(realtime ?? planned);
        if (!Number.isFinite(date) || date < now - 60_000) continue;
        const cancelled = row?.cancelled === true || row?.vehicle?.cancelled === true;
        const key = JSON.stringify([line, direction, planned, realtime, cancelled]);
        if (seen.has(key)) continue;
        seen.add(key);
        result.push({ line, direction, planned, realtime, cancelled });
      }
    }
  }
  return result.sort((a, b) => Date.parse(a.realtime ?? a.planned) - Date.parse(b.realtime ?? b.planned)).slice(0, 20);
}

async function readJson(response, max = limit) {
  if (!response.ok || Number(response.headers.get('content-length')) > max || !response.body)
    throw new Error('Invalid response from data provider');
  const read = response.body.getReader();
  const decoder = new TextDecoder('utf-8', { fatal: true });
  let size = 0, json = '';
  try {
    for (;;) {
      const { done, value } = await read.read();
      if (done) return JSON.parse(json + decoder.decode());
      size += value.byteLength;
      if (size > max) throw new Error('Feed exceeds response size limit');
      json += decoder.decode(value, { stream: true });
    }
  } catch (error) {
    await read.cancel().catch(() => {});
    throw error;
  } finally { read.releaseLock(); }
}

function response(data, origin, status = 200, extra = {}) {
  const headers = { 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff', Vary: 'Origin', ...extra };
  if (origin === siteOrigin) headers['Access-Control-Allow-Origin'] = siteOrigin;
  return status === 204 ? new Response(null, { status, headers }) : Response.json(data, { status, headers });
}

export function createGateway({ upstream = ((url, options) => fetch(url, options)), now = Date.now,
  storage = () => globalThis.caches?.default, timeoutMs = 5_000, allowAlternative = true } = {}) {
  const local = new Map(), inflight = new Map(), cooldown = new Map();
  const starts = [];
  let active = 0;
  let providerPauseUntil = 0;
  let alternative = null, alternativeAttempt = 0;
  function abortAfter(ms) {
    const controller=new AbortController();
    const timer=setTimeout(()=>controller.abort(),ms);
    return {signal:controller.signal,stop:()=>clearTimeout(timer)};
  }
  async function alternateFor(kind,station) {
    if(!allowAlternative)return null;
    const time=now();
    if(!alternative||time-Date.parse(alternative.fetchedAt)>35_000) {
      if(time-alternativeAttempt<35_000)return null;
      alternativeAttempt=time;
      const lifetime=abortAfter(timeoutMs);
      try {
        alternative=await fetchAlternative(upstream,{signal:lifetime.signal,now});
      } finally {lifetime.stop();}
    }
    const items=kind==='alerts'?alternative.alerts:alternative.departures(station);
    if(!items||time-Date.parse(alternative.fetchedAt)>90_000)return null;
    return {status:'live',fetchedAt:alternative.fetchedAt,items,
      note:'GTFS-Realtime · '+alternativeSource+(kind==='departures'?' · wenn keine Zielangabe vorhanden, wird sie nicht geschätzt.':'')};
  }

  async function getFeed(kind, station, originUrl) {
    const key = station ? 'departures/' + station : 'alerts';
    const ttl = station ? 8 * 60_000 : 6 * 60 * 60_000;
    const instant = now();
    const cacheKey = new Request(new URL('/__transit_snapshot/v1/' + key, originUrl));
    const store = storage();
    let snapshot = local.get(key);
    if ((!snapshot || instant - Date.parse(snapshot.fetchedAt) >= freshFor) && store) {
      try {
        const match = await store.match(cacheKey);
        if (match) {
          const value = await readJson(match);
          if (value?.status === 'live' && Array.isArray(value.items) &&
              Number.isFinite(Date.parse(value.fetchedAt)) &&
              (!snapshot || Date.parse(value.fetchedAt) > Date.parse(snapshot.fetchedAt))) {
            snapshot = value;
            local.set(key, value);
          }
        }
      } catch { /* cache failure is independent of provider availability */ }
    }
    const age = snapshot ? now() - Date.parse(snapshot.fetchedAt) : Infinity;
    if (age >= 0 && age < freshFor) return snapshot;
    const fallback = () => snapshot && now() - Date.parse(snapshot.fetchedAt) < ttl
      ? { ...snapshot, status: 'stale', note: paused } : unavailable;
    if (inflight.has(key)) return inflight.get(key);
    const start = now();
    while (starts.length && starts[0] <= start - 60_000) starts.shift();
    if (start < providerPauseUntil || start < (cooldown.get(key) ?? 0) || active >= 2 ||
        (station && starts.length >= 11) || starts.length >= 12) return fallback();

    starts.push(start);
    active++;
    cooldown.set(key, start + freshFor);
    const request = (async () => {
      let observedStatus = null, providerError = "";
      const lifetime=abortAfter(timeoutMs);
      try {
        const path = station ? 'monitor?diva=' + station :
          'trafficInfoList?name=stoerunglang&name=stoerungkurz&name=aufzugsinfo';
        const raw = await upstream(provider + path, { redirect: 'manual',
          signal: lifetime.signal, headers: { Accept: 'application/json' } });
        observedStatus=raw.status;
        if (raw.status === 429) {
          const retry = raw.headers.get('Retry-After');
          const offered = /^\d+$/.test(retry ?? '') ? Number(retry) * 1000 : Date.parse(retry) - now();
          providerPauseUntil = Math.max(providerPauseUntil, now() + Math.min(300_000, Math.max(35_000, offered || 60_000)));
        }
        if (!raw.ok) console.warn("Wiener Linien feed HTTP", raw.status);
        const body = await readJson(raw);
        const timestamp = now();
        const value = { status: 'live', fetchedAt: new Date(timestamp).toISOString(),
          items: (kind === 'alerts' ? alerts : departures)(body, timestamp), note: null };
        local.set(key, value);
        if (store) try {
          await store.put(cacheKey, Response.json(value, {
            headers: { 'Cache-Control': 'public, max-age=' + Math.ceil(ttl / 1000) },
          }));
        } catch { /* keep in-process snapshot */ }
        return value;
      } catch (error) {
        providerError=observedStatus===null?String(error?.message??"Netzfehler").slice(0,100):"HTTP "+observedStatus;
        try {
          const value=await alternateFor(kind,station);
          if(value){local.set(key,value);return value;}
        } catch (alt) {
          providerError += "; Ersatzfeed: " + String(alt?.message??"unbekannt").slice(0,100);
        }
        const current=fallback();
        return {...current, note: current.note+' ('+providerError+')'};
      } finally {lifetime.stop();}
    })();
    inflight.set(key, request);
    try { return await request; }
    finally { active--; inflight.delete(key); }
  }

  return async function handle(request) {
    const url = new URL(request.url);
    const origin = request.headers.get('Origin');
    if (origin !== null && origin !== siteOrigin) return response(null, origin, 403);
    const station = /^\/api\/departures\/(\d{8})$/.exec(url.pathname)?.[1];
    const isAlerts = url.pathname === '/api/alerts';
    if (url.search || (!isAlerts && (!station || !knownStations.has(station)))) return response(null, origin, 404);
    if (request.method === 'OPTIONS' && origin === siteOrigin &&
        request.headers.get('Access-Control-Request-Method') === 'GET') {
      return response(null, origin, 204, { 'Access-Control-Allow-Methods': 'GET, OPTIONS', 'Access-Control-Max-Age': '600' });
    }
    if (request.method !== 'GET') return response(null, origin, 405, { Allow: 'GET, OPTIONS' });
    return response(await getFeed(isAlerts ? 'alerts' : 'departures', station, url.origin), origin);
  };
}

export default { fetch: createGateway() };
