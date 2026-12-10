# Linienlage Hosted Gateway

Dependency-free Cloudflare Worker for the public Linienlage Wien site, returning
the current C# `Feed<T>` contract from the official Wiener Linien OGD feed.

- `GET /api/alerts`
- `GET /api/departures/{DIVA}` for stations in the checked-in GTFS map.
- Attribution: [Wiener Linien Open Data](https://www.wienerlinien.at/open-data).
- `live` means a successful fetch in the last 35 s; upstream failure serves a
  previous real snapshot as `stale` until 8 min for departures / 6 h for alerts.
  With no usable data, `unavailable` contains no example records.
- Browser CORS is limited to the exact public site origin declared in
  `worker.mjs`. There are no cookies, credentials, client identifiers or
  application-level user data logs. The Cloudflare Cache API stores only
  normalized transit data. It is local to each Cloudflare data center, so the
  in-isolate coalescing and rate cap are not a cross-region/global lock.

Regenerate the station IDs after updating the map:

```sh
node HostedGateway/generate-stations.mjs
node --test HostedGateway/worker.test.mjs
```

Deploy from this directory with `wrangler deploy` in an authorized Cloudflare
account, then configure the public client to use the verified HTTPS Worker URL.
No credentials or account IDs belong in source control.
