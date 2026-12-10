import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { alerts, departures, createGateway, siteOrigin } from './worker.mjs';
import { stationIds } from './stations.mjs';

const zero = Date.parse('2026-12-10T09:00:00Z');
const first = '60201320';
const good = { data: { trafficInfos: [] }, message: { messageCode: 1 } };
function req(path, origin = siteOrigin, method = 'GET', headers = {}) {
  const request = new Request('https://mock-worker.example' + path,
    { method, headers: { ...(origin ? { Origin: origin } : {}), ...headers } });
  return request;
}
const parse = async (handler, path = '/api/alerts') => (await handler(req(path))).json();

test('allowlist exactly matches the generated map catalogue', () => {
  const { stations } = JSON.parse(readFileSync(new URL('../Client/wwwroot/data/network.json', import.meta.url), 'utf8'));
  assert.deepEqual(stationIds, [...new Set(stations.map(s => s.id))].sort((a,b) => a-b));
});

test('public GET endpoints and the exact CORS origin are the only browser routes', async () => {
  let calls = 0;
  const gateway = createGateway({ upstream: async () => { calls++; return Response.json(good); } });
  assert.equal((await gateway(req('/api/alerts', 'https://other.example'))).status, 403);
  assert.equal((await gateway(req('/api/alerts', 'null'))).status, 403);
  for (const path of ['/whatever', '/api/alerts?url=https://somewhere.example',
    '/api/departures/60200000','/api/departures/%36%30%32%30%31%33%32%30']) {
    assert.equal((await gateway(req(path))).status, 404);
  }
  assert.equal((await gateway(req('/api/alerts', siteOrigin, 'POST'))).status, 405);
  const preflight = await gateway(req('/api/alerts', siteOrigin, 'OPTIONS', { 'Access-Control-Request-Method': 'GET' }));
  assert.equal(preflight.status, 204);
  assert.equal(preflight.headers.get('access-control-allow-origin'), siteOrigin);
  assert.equal(calls, 0);
  const ok = await gateway(req('/api/alerts'));
  assert.equal(ok.headers.get('access-control-allow-origin'), siteOrigin);
  assert.equal(ok.headers.get('vary'), 'Origin');
  assert.equal((await ok.json()).status, 'live');
});

test('provider alerts match C# fields: dates, duplicates, categories and line normalization', () => {
  const de = '2026-12-10T10:01:00+0100';
  const base = { name: 'notice', title: 'Hinweis', relatedLines: ['U1', 'u1', 17, 'D'],
    description: 'Umleitung', attributes: { reason: 'Unfall', station: 'Karlsplatz' } };
  const notices = [
    { ...base, name: 'past', time: { end: '2026-12-10T09:55:00+0100' } },
    { ...base, name: 'elevator', refTrafficInfoCategoryId: 7 },
    { ...base, name: 'future', time: { start: de } },
    { ...base, time: { end: de } }, { ...base, title: 'duplicate' }
  ];
  const out = alerts({ data: { trafficInfos: notices, trafficInfoCategories: [{ id: 7, name: 'aufzugsinfo' }] } }, zero);
  assert.deepEqual(out[0], { id: 'notice', title: 'Hinweis', detail: 'Umleitung · Unfall', category: 'hinweis',
    station: 'Karlsplatz', lines: ['U1','D'], starts: null, ends: '2026-12-10T09:01:00.000Z' });
  assert.deepEqual(out.map(r => [r.id, r.category]), [['notice','hinweis'],['future','hinweis'],['elevator','aufzugsinfo']]);
  assert.throws(() => alerts({ message: { messageCode: 2 }, ...{ data: good.data } }, zero));
  assert.throws(() => alerts({ data: {} }, zero));
});

test('departures are deduplicated, sorted and capped with real and planned time kept distinct', () => {
  const dep = { timePlanned: '2026-12-10T10:00:00+0100', timeReal: '2026-12-10T10:02:00+0100' };
  const row = { departureTime: dep, vehicle: { cancelled: true } };
  const monitor = { data: { monitors: [{ lines: [{ name: 'U1', towards: 'Leopoldau',
    departures: { departure: [{ departureTime: { timePlanned: 'bad' } }, row, row] } }] }] } };
  assert.deepEqual(departures(monitor, zero), [{ line: 'U1', direction: 'Leopoldau', planned: '2026-12-10T09:00:00.000Z',
    realtime: '2026-12-10T09:02:00.000Z', cancelled: true }]);
  assert.equal(departures(monitor, zero + 200_000).length, 0);
});

test('known station monitor host/query is fixed, concurrent refreshes coalesce by key and 35s cache holds', async () => {
  let current = zero;
  const paths = [];
  const gateway = createGateway({ now: () => current, upstream: async (url, init) => {
    assert.equal(init.redirect, 'manual');
    paths.push(url);
    await new Promise(resolve => setImmediate(resolve));
    return Response.json({ data: { monitors: [] } });
  } });
  const path = '/api/departures/' + first;
  assert.ok((await Promise.all(Array.from({ length: 10 }, () => parse(gateway, path)))).every(x => x.status === 'live'));
  assert.deepEqual(paths, ['https://www.wienerlinien.at/ogd_realtime/monitor?diva=' + first]);
  current += 34_999;
  await parse(gateway, path);
  assert.equal(paths.length, 1);
  current += 1;
  await parse(gateway, path);
  assert.equal(paths.length, 2);
});

test('on errors a limited real snapshot is explicitly stale; stale never becomes fresh across cache instances', async () => {
  let current = zero;
  const map = new Map();
  const storage = () => ({
    async match(key) { return map.get(key.url)?.clone(); },
    async put(key, value) { map.set(key.url, value.clone()); }
  });
  const clock = () => current;
  const firstGateway = createGateway({ now: clock, storage, upstream: async () => Response.json({ data: { monitors: [] } }) });
  const path = '/api/departures/' + first;
  const fetched = await parse(firstGateway, path);
  assert.equal(fetched.status, 'live');
  const secondGateway = createGateway({ now: clock, storage, upstream: async () => new Response('fail', { status: 502 }) });
  current += 35_000;
  const stale = await parse(secondGateway, path);
  assert.equal(stale.status, 'stale');
  assert.equal(stale.fetchedAt, fetched.fetchedAt);
  current = zero + 8 * 60_000;
  const unavailable = await parse(secondGateway, path);
  assert.deepEqual([unavailable.status, unavailable.fetchedAt, unavailable.items], ['unavailable', null, []]);
});

test('empty source collections are real; oversized, timed-out, rate-limited and malformed data are not', async () => {
  const timeout = async (_url, { signal }) => {
    await new Promise((resolve) => setTimeout(resolve, 12));
    signal.throwIfAborted();
    return Response.json(good);
  };
  for (const upstream of [
    async () => new Response('oversized', { headers: { 'Content-Length': '2000001' } }),
    async () => Response.json({ data: {} }),
    async () => new Response(null, { status: 429 }),
    timeout,
  ]) assert.equal((await parse(createGateway({ timeoutMs: 5, upstream }))).status,'unavailable');
  assert.equal((await parse(createGateway({ upstream: async () => Response.json(good) }))).status,'live');
});

test('concurrency and rolling request volume are bounded', async () => {
  let count = 0;
  const gateway = createGateway({ now: () => zero, upstream: async (url) => {
    count++;
    await new Promise(resolve => setImmediate(resolve));
    return Response.json(url.includes('monitor') ? { data: { monitors: [] } } : good);
  } });
  const path = id => '/api/departures/' + id;
  const three = await Promise.all(stationIds.slice(0, 3).map(id => parse(gateway, path(id))));
  assert.equal(count, 2);
  assert.equal(three.filter(x => x.status === 'unavailable').length, 1);
  for (const id of stationIds.slice(3, 25)) await parse(gateway, path(id));
  assert.equal(count, 11);
  assert.equal((await parse(gateway)).status, 'live');
  assert.equal(count, 12);
});
