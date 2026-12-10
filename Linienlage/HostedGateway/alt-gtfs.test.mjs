import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fetchAlternative, parseAlternative, alternativeFeed } from './alt-gtfs.mjs';

const now = Date.parse('2026-12-10T12:00:00Z'), unix = now / 1000;
const combine = (...rows) => Buffer.concat(rows);
function vi(n) {
  let x = BigInt.asUintN(64, BigInt(n)), bytes = [];
  while (x >= 128n) { bytes.push(Number(x & 127n) + 128); x >>= 7n; }
  return Buffer.from([...bytes, Number(x)]);
}
const value = (f, n) => combine(vi(f * 8), vi(n));
const message = (f, ...chunks) => {
  const b = combine(...chunks);
  return combine(vi(f * 8 + 2), vi(b.length), b);
};
const string = (f, txt) => message(f, Buffer.from(txt));
const translate = (txt, lang) => message(1, string(1, txt), string(2, lang));
const feed = (...e) => combine(message(1, string(1, '2.0'), value(3, unix)), ...e);

function stop(id, time, delay, relative, options) {
  return message(2, string(4, id), message(options?.arrivalOnly ? 2 : 3, value(2, time), value(1, delay)), value(5, relative ?? 0));
}
function trip(id, line, relationship, ...stops) {
  return message(2, string(1, id), message(3, message(1, string(1, id),
    string(5, '22-' + line + '-j26-1'), value(4, relationship)), ...stops));
}
function alert(id, title, end, effect, opts = {}) {
  return message(2, string(1, id), message(5,
    message(1, value(1, unix - 1000), value(2, end)),
    message(5, string(2, '22-U4-j26-1'), string(5, 'at:49:1040:0:1')),
    message(5, string(2, '22-U4-j26-1')), value(7, effect),
    message(10, translate('English', 'en'), translate(title, 'de-AT')),
    message(11, translate('Bahnsteig Richtung A', 'de'), translate(opts.lift ? 'Aufzug ausgefallen' : 'Instandsetzung', 'de'))));
}

test('projects verified realtime departure, negative delay and configured headsign', () => {
  const data = feed(
    trip('a', 'U4', 0, stop('at:49:1040:0:1', unix + 60, -30)),
    trip('b', 'U4', 0, stop('at:49:1040:0:1', unix + 90, 60, 2)),
    trip('c', 'U4', 3, stop('at:49:1040:0:1', unix + 120, 0)),
    trip('d', 'U4', 0, stop('at:49:1040:0:1', unix + 180, 0, 0, { arrivalOnly: true })),
    trip('e', 'U4', 0, stop('at:48:1040:0:1', unix + 210, 0)),
  );
  const actual = parseAlternative(data, now, { headsign: (id) => id === 'a' ? 'Hütteldorf' : '' });
  assert.equal(actual.fetchedAt, '2026-12-10T12:00:00.000Z');
  assert.equal(actual.stationsWithDepartures, 1);
  assert.deepEqual(actual.departures('60201040'), [{ line: 'U4', direction: 'Hütteldorf', planned: '2026-12-10T12:01:30.000Z',
    realtime: '2026-12-10T12:01:00.000Z', cancelled: false }]);
  assert.deepEqual(actual.departures('60201050'), []);
});
test('filters expired alerts, deduplicates line selectors, preserves compound German description', () => {
  const actual = parseAlternative(feed(
    alert('old', 'Alt', unix - 1, 11),
    alert('lift', 'Karlsplatz', unix + 1, 11, { lift: true }),
    alert('disruption', 'Verspätungen', unix + 100, 2)
  ), now);
  assert.equal(actual.alerts.length, 2);
  assert.deepEqual(actual.alerts[0].lines, ['U4']);
  assert.equal(actual.alerts[0].category, 'stoerungkurz');
  assert.equal(actual.alerts[1].category, 'aufzugsinfo');
  assert.equal(actual.alerts[1].detail, 'Bahnsteig Richtung A · Aufzug ausgefallen');
  assert.equal(actual.alerts[1].station, 'Karlsplatz');
});
test('rejects stale timestamps, incremental, malformed and oversized feeds', () => {
  assert.throws(() => parseAlternative(feed(), now + 90_001));
  assert.throws(() => parseAlternative(message(1, string(1, '2.0'), value(2, 1), value(3, unix)), now));
  assert.throws(() => parseAlternative(Buffer.from([10, 2, 10]), now));
  assert.throws(() => parseAlternative(Buffer.alloc(2_000_001), now));
});
test('fetches only fixed origin; refuses redirects and unexpected payloads', async () => {
  const result = await fetchAlternative(async (url, opts) => {
    assert.equal(url, alternativeFeed);
    assert.equal(opts.redirect, 'error');
    return new Response(feed(), { headers: { 'Content-Type': 'application/x-protobuf' } });
  }, { now: () => now });
  assert.equal(result.stationsWithDepartures, 0);
  await assert.rejects(() => fetchAlternative(async () => new Response('<html/>')));
});
