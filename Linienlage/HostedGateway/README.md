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

From the `Linienlage` directory, regenerate the station IDs after updating the map and run the gateway tests:

```sh
node HostedGateway/generate-stations.mjs
node --test HostedGateway/*.test.mjs
```

The tests use fixtures for the feeds, address results and journeys; they do not depend on a live transit provider.

Deploy from this directory with `wrangler deploy` in an authorized Cloudflare
account, then configure the public client to use the verified HTTPS Worker URL.
No credentials or account IDs belong in source control.

## Web on [linienlage.jnstbr.com](https://linienlage.jnstbr.com/)

The production Worker `linienlage-wien-web` uses `wrangler.web.toml` and
the browser build from `../Client`. This is separate from the gateway-only
configuration. Cloudflare Workers Builds: repository `strbjan/dotnet-portfolio`,
root directory `Linienlage`, production branch `main`, watch path
`Linienlage/**`, build `bash scripts/build-cloudflare-web.sh`, deploy
`bash scripts/deploy-cloudflare-web.sh`, turn off non-production builds.
Install the Cloudflare GitHub app only for the selected repository. Keep
the hosted build credential in Cloudflare, not in this checkout.

The deploy script promotes a single validated version of the existing Worker
and does not touch the custom domain or triggers. The station-only route accepts the two selected public station IDs; the address journey below accepts a pair of locations in Vienna. Both use the official Wiener Linien EFA service. Published times may be schedule estimates.

### Vienna address journeys

The browser submits the two entered locations and (optionally) a departure time
in Europe/Vienna to same-origin `POST /api/journey`. The Worker forwards only
these route parameters to the [Wiener Linien Open Data EFA API](https://data.wien.gv.at/pdf/wiener-linien-routing.pdf),
does not cache address searches, removes the upstream session/request envelope,
and asks the user to confirm fuzzy or ambiguous matches. Vienna municipality
codes on provider locations/stops limit the results to Vienna. For addresses
without a precise house number, EFA supplies a location on the street.
The existing GET contract remains limited to known public station IDs.

Times may be scheduled, including when browsing up to seven days forward.
Only provider-supplied path coordinates are drawn; no gaps are filled with
guessed lines. The map uses the original Vienna street/water background and
expands its route view for edge districts.

Autocomplete uses same-origin `POST /api/address` with `{"query":"Hohlw"}`.
Address suggestions come from the public ViennaGIS address service; only
canonical names, confirmed municipal districts and WGS84 points within Vienna
are returned. Queries are not logged or cached by this app. Datenquelle:
Stadt Wien – [data.wien.gv.at](https://data.wien.gv.at/).

The journey endpoint requests EFA's compact coordinate string format to fit
full sets of real vehicle/walking shapes within the response budget.

Walking guidance uses EFA's own `itdITPathDescription` street, turn and path
indices where available. Street labels are anchored to those route vertices
and shown only in the close walking view; no additional map service receives
route locations. An incomplete path remains visible in the list without
invented map geometry.
