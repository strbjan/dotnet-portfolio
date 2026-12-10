// Zuugle's normalized GTFS-RT feed. Data: Stadt Wien – Wiener Linien (CC BY 4.0).
// Schema: https://gtfs.org/documentation/realtime/proto/
export const alternativeFeed = 'https://wiener-linien-gtfs-rt.zuugle-services.com/feed/wienerlinien-rt.pb';
export const alternativeSource = 'Stadt Wien – Wiener Linien (CC BY 4.0), via Zuugle';
const limit = 2_000_000;
const utf8 = new TextDecoder('utf-8', { fatal: true });

function bad() { throw new Error('Invalid alternative GTFS Realtime feed'); }
function fields(buffer) {
  const values = new Map();
  let i = 0;
  function varint() {
    let v = 0n;
    for (let j = 0n; j < 10n && i < buffer.length; ++j) {
      const byte = buffer[i++];
      if (j === 9n && byte > 1) bad();
      v |= BigInt(byte & 127) << (j * 7n);
      if (!(byte & 128)) return v;
    }
    bad();
  }
  while (i < buffer.length) {
    const tag = Number(varint());
    if (!Number.isSafeInteger(tag) || tag < 8 || tag > 0xffffffff) bad();
    const id = tag >>> 3, wire = tag & 7;
    let value;
    if (wire === 0) value = varint();
    else {
      const length = wire === 2 ? Number(varint()) : wire === 1 ? 8 : wire === 5 ? 4 : -1;
      if (length < 0 || length > buffer.length - i) bad();
      if (wire === 2) value = buffer.subarray(i, i + length);
      i += length;
    }
    if (value !== undefined) {
      if (!values.has(id)) values.set(id, []);
      values.get(id).push(value);
    }
  }
  return values;
}
const entries = (f, id) => f.get(id) ?? [];
const first = (f, id) => entries(f, id)[0];
const nested = (v) => {
  if (!(v instanceof Uint8Array)) bad();
  return fields(v);
};
const optional = (f, id) => first(f, id) === undefined ? new Map() : nested(first(f, id));
const str = (f, id) => {
  const value = first(f, id);
  if (value === undefined) return '';
  if (!(value instanceof Uint8Array)) bad();
  return utf8.decode(value);
};
const num = (f, id) => {
  const value = first(f, id);
  if (value === undefined) return null;
  if (typeof value !== 'bigint' || value > BigInt(Number.MAX_SAFE_INTEGER)) bad();
  return Number(value);
};
const signedDelay = (f, id) => {
  const value = first(f, id);
  if (value === undefined) return null;
  if (typeof value !== 'bigint') bad();
  return Number(BigInt.asIntN(32, value));
};
const iso = (value) => Number.isSafeInteger(value) && value > 0 && value <= 8_640_000_000_000
  ? new Date(value * 1000).toISOString() : null;

function diva(id) {
  const match = /^at:49:(\d{1,5})(?::\d+){0,2}$/.exec(id);
  return match ? String(60_200_000 + Number(match[1])) : null;
}
function route(id) {
  return /^\d+-([a-z0-9]+)-j\d{2}-\d+$/i.exec(id)?.[1]?.toUpperCase() ?? null;
}
function translated(f, id) {
  const strings = entries(optional(f, id), 1).map(nested);
  const preferred = strings.filter((s) => /^de(?:-|$)/i.test(str(s, 2)));
  return [...new Set((preferred.length ? preferred : strings.slice(0, 1))
    .map(s => str(s, 1).trim()).filter(Boolean))].join(' · ');
}
function serviceAlert(id, f, now) {
  const intervals = entries(f, 1).map(nested).map(t => [num(t, 1), num(t, 2)])
    .filter(([, end]) => !end || end * 1000 > now)
    .sort(([a],[b]) => (a ?? 0) - (b ?? 0));
  if (entries(f, 1).length && !intervals.length) return null;
  const title = translated(f, 10).trim(), detail = translated(f, 11).trim();
  if (!title) return null;
  const selectors = entries(f, 5).map(nested);
  const lines = [...new Set(selectors.map(s => route(str(s, 2))).filter(Boolean))];
  const starts = iso(intervals[0]?.[0]), ends = iso(intervals[0]?.[1]);
  // GTFS accessibility-issue alerts are broader than lifts; only label when text confirms it.
  const accessibility = num(f, 7) === 11;
  const category = /aufzug|lift\b/i.test(title + ' ' + detail) ? 'aufzugsinfo' :
    accessibility ? 'hinweis' : (starts && Date.parse(starts) > now ? 'stoerunglang' : 'stoerungkurz');
  return { id: 'zuugle-' + id, title, detail, category, lines,
    station: accessibility && selectors.some(s => diva(str(s, 5))) ? title : null, starts, ends };
}
function projectTrip(f, now, byStation, headsign) {
  const trip = optional(f, 1);
  const tripId = str(trip, 1), line = route(str(trip, 5)), relationship = num(trip, 4);
  if (!tripId || !line || relationship === 3 || relationship === 7) return;
  const key = [tripId, str(trip, 2), str(trip, 3)].join('|');
  for (const raw of entries(f, 2)) {
    const stop = nested(raw), station = diva(str(stop, 4));
    if (!station || [1, 2].includes(num(stop, 5))) continue;
    // Do not infer a departure from an arrival or from a stop without a timestamp.
    const event = optional(stop, 3), seconds = num(event, 2), realtime = iso(seconds);
    if (!realtime || seconds * 1000 < now - 60_000 || seconds * 1000 > now + 60 * 60_000) continue;
    const delay = signedDelay(event, 1);
    const planned = delay !== null && Math.abs(delay) <= 86_400 ? iso(seconds - delay) : null;
    const direction = headsign(tripId, line, station) ?? '';
    if (!byStation.has(station)) byStation.set(station, new Map());
    byStation.get(station).set(key, { line, direction, planned, realtime, cancelled: false });
  }
}
export function parseAlternative(buffer, now = Date.now(), { headsign = () => '' } = {}) {
  if (!(buffer instanceof Uint8Array) || buffer.byteLength > limit) bad();
  const feed = fields(buffer), header = optional(feed, 1), timestamp = num(header, 3);
  const fetchedAt = iso(timestamp);
  if (!['1.0', '2.0'].includes(str(header, 1)) || (num(header, 2) ?? 0) !== 0 ||
      !fetchedAt || Math.abs(now - timestamp * 1000) > 90_000) bad();
  const alerts = [], byStation = new Map(), seen = new Set();
  for (const raw of entries(feed, 2)) {
    const entity = nested(raw), id = str(entity, 1);
    if (!id || seen.has(id) || num(entity, 2) === 1) continue;
    seen.add(id);
    if (first(entity, 5) !== undefined) {
      const alert = serviceAlert(id, optional(entity, 5), now);
      if (alert) alerts.push(alert);
    }
    if (first(entity, 3) !== undefined) projectTrip(optional(entity, 3), now, byStation, headsign);
  }
  alerts.sort((a, b) => Number(a.category === 'aufzugsinfo') - Number(b.category === 'aufzugsinfo') ||
    Number(Date.parse(a.starts) > now) - Number(Date.parse(b.starts) > now));
  return {
    fetchedAt, alerts: alerts.slice(0, 120),
    departures: (station) => [...(byStation.get(String(station))?.values() ?? [])]
      .sort((a, b) => a.realtime.localeCompare(b.realtime)).slice(0, 20),
    stationsWithDepartures: byStation.size,
  };
}

export async function fetchAlternative(upstream = fetch, { signal, now = Date.now, headsign } = {}) {
  const response = await upstream(alternativeFeed, { signal, redirect: 'error' });
  if (!response.ok || response.headers.get('content-type')?.split(';')[0] !== 'application/x-protobuf' ||
      Number(response.headers.get('content-length')) > limit || !response.body) bad();
  const parts = [], reader = response.body.getReader();
  let size = 0;
  try {
    for (;;) {
      const { value, done } = await reader.read();
      if (done) break;
      size += value.byteLength;
      if (size > limit) bad();
      parts.push(value);
    }
  } catch (error) {
    await reader.cancel().catch(() => {});
    throw error;
  } finally { reader.releaseLock(); }
  const bytes = new Uint8Array(size);
  let offset = 0;
  for (const part of parts) { bytes.set(part, offset); offset += part.byteLength; }
  return parseAlternative(bytes, now(), { headsign });
}
