"use strict";
const $ = id => document.getElementById(id);
const app = { rows: [], selected: null, trace: null, limit: 150, demo: false, nextKey: 0 };
const panel = $("dialog");
const safe = (tag, cls, txt) => {
  const item = document.createElement(tag);
  if (cls) item.className = cls;
  if (txt !== undefined) item.textContent = txt;
  return item;
};
const button = (label, action, cls) => {
  const btn = safe("button", cls, label);
  btn.type = "button";
  btn.addEventListener("click", action);
  return btn;
};
function flash(text = "", issues = []) {
  const p = $("notice");
  p.textContent = text;
  if (issues.length) {
    const details = safe("details");
    details.append(safe("summary", "", "Übersprungene Zeilen"), safe("pre", "", issues.map(i => `Zeile ${i.line}: ${i.reason}`).join("\n")));
    p.append(details);
  }
  p.hidden = !text;
}
async function request(path, payload) {
  const res = await fetch(path, payload ? {
    method: "POST", headers: { "Content-Type": "application/json", "X-Incident-Replay": "1" },
    body: JSON.stringify(payload)
  } : undefined);
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new Error(data?.message || `Anfrage fehlgeschlagen (HTTP ${res.status}).`);
  return data;
}
function time(row) {
  return row.timestamp.slice(11, 19) + "." + (row.timestamp.split(".")[1] || "").slice(0, 3).replace(/\D.*$/, "").padEnd(3, "0");
}
function merge(batches) {
  for (const batch of batches)
    for (const row of batch.entries)
      app.rows.push({ ...row, key: ++app.nextKey });
  app.rows.sort((a, b) => Date.parse(a.timestamp) - Date.parse(b.timestamp) ||
    fraction(a.timestamp) - fraction(b.timestamp) || a.key - b.key);
  const source = $("source"), previous = source.value;
  source.replaceChildren(new Option("Alle Quellen", ""));
  for (const name of [...new Set(app.rows.map(row => row.source))].sort())
    source.add(new Option(name, name));
  source.value = [...source.options].some(o => o.value === previous) ? previous : "";
  render();
}
function fraction(ts) {
  return Number((/\.(\d+)/.exec(ts)?.[1] || "").padEnd(7, "0"));
}
function scopeTrace(trace) {
  reset(false);
  app.trace = trace;
  $("query").value = trace;
  app.limit = 150;
  render();
  if (!document.querySelector("tbody .selected")) {
    const first = app.rows.find(r => r.traceId === trace);
    if (first) select(first);
  }
}
function select(row) { app.selected = row.key; render(); document.querySelector("tbody .selected button")?.focus({preventScroll: true}); }
function reset(renderNow = true) {
  $("query").value = $("source").value = $("level").value = "";
  app.trace = null;
  app.limit = 150;
  if (renderNow) render();
}
function render() {
  const total = app.rows.length;
  $("total").textContent = total;
  $("countSources").textContent = new Set(app.rows.map(r => r.source)).size;
  $("errors").textContent = app.rows.filter(r => r.level === "ERROR").length;
  const multiDay = total > 1 && app.rows[0].timestamp.slice(0, 10) !== app.rows.at(-1).timestamp.slice(0, 10);
  $("window").textContent = multiDay ? `${app.rows[0].timestamp.slice(0, 10)}–${app.rows.at(-1).timestamp.slice(0, 10)}` : total ? `${app.rows[0].timestamp.slice(11, 19)}–${app.rows.at(-1).timestamp.slice(11, 19)}` : "–";
  $("demo-note").hidden = !app.demo;
  $("clear").hidden = !total;
  const terms = $("query").value.toLocaleLowerCase().trim().split(/\s+/).filter(Boolean);
  const rows = app.rows.filter(r =>
    (!$("source").value || r.source === $("source").value) &&
    (!$("level").value || r.level === $("level").value) &&
    (app.trace ? r.traceId === app.trace : terms.every(x => `${r.message} ${r.source} ${r.traceId || ""}`.toLocaleLowerCase().includes(x))));
  $("matches").textContent = rows.length > app.limit ? `${app.limit} von ${rows.length} Ereignissen`  : rows.length === 1 ? "1 Ereignis" : `${rows.length} Ereignisse`;
  $("empty").hidden = !!rows.length;
  $("empty").textContent = total ? "Keine Treffer für diese Filter." : "Lade die Demo oder importiere dein erstes Log.";
  $("more").hidden = rows.length <= app.limit;
  $("events").replaceChildren(...rows.slice(0, app.limit).map(row => {
    const tr = safe("tr", app.selected === row.key ? "selected" : "");
    const msg = safe("td");
    const btn = button(row.message, () => select(row), "event");
    btn.setAttribute("aria-pressed", String(app.selected === row.key));
    msg.append(btn);
    const lev = safe("td");
    lev.append(safe("span", "lev " + row.level.toLowerCase(), row.level));
    const timestamp = safe("td", "time", (multiDay ? row.timestamp.slice(0, 10) + " " : "") + time(row));
    timestamp.title = row.timestamp;
    tr.append(timestamp, lev, safe("td", "origin", row.source), msg);
    return tr;
  }));
  const detail = $("detail");
  const row = rows.find(r => r.key === app.selected);
  if (!row) {
    detail.replaceChildren(safe("p", "empty", "Wähle ein Ereignis aus der Zeitachse."));
    return;
  }
  const dict = safe("dl");
  for (const [label, value] of [["Zeitstempel (UTC)", row.timestamp], ["Quelle / Zeile", `${row.source} / #${row.line}`], ["Trace-ID", row.traceId || "Nicht vorhanden"]])
    dict.append(safe("dt", "", label), safe("dd", "", value));
  const raw = safe("pre", "raw", row.raw);
  detail.replaceChildren(safe("span", "lev " + row.level.toLowerCase(), row.level), safe("h3", "", row.message), dict);
  if (row.traceId) detail.append(button("Nur diese Trace-ID", () => scopeTrace(row.traceId)));
  detail.append(safe("h4", "", "ORIGINALZEILE"), raw);
}

$("query").addEventListener("input", () => { app.trace = null; app.limit = 150; render(); });
for (const name of ["source", "level"]) $(name).addEventListener("change", () => { app.limit = 150; render(); });
$("reset").addEventListener("click", () => reset());
$("more").addEventListener("click", () => { app.limit += 150; render(); });
$("demo-trace").addEventListener("click", () => scopeTrace("req-81a"));
$("clear").addEventListener("click", () => {
  if (!confirm("Alle Ereignisse dieser Sitzung entfernen?")) return;
  app.demo = false; app.rows = []; app.selected = null;
  reset(false);
  merge([]);
  flash("Sitzung geleert.");
});
$("demo").addEventListener("click", async () => {
  if (app.demo) { flash("Die Demo ist bereits in dieser Sitzung geladen."); return; }
  $("demo").disabled = true;
  try {
    const data = await request("/api/demo");
    if (app.rows.length + data.reduce((n, batch) => n + batch.entries.length, 0) > 10_000) throw new Error("Sitzungslimit: 10.000 Ereignisse. Bitte zuerst die Sitzung leeren.");
    app.demo = true;
    merge(data);
    flash("Fiktiver Checkout-Störfall geladen.");
    const focus = app.rows.find(r => r.level === "ERROR" && r.traceId === "req-81a");
    if (focus !== undefined) { app.selected = focus.key; render(); }
  } catch (e) { flash(e.message); }
  finally { $("demo").disabled = false; }
});
function formError(message = "") { $("form-error").textContent = message; $("form-error").hidden = !message; }
$("import").addEventListener("click", () => { $("form").reset(); formError(); panel.showModal(); $("input-name").focus(); });
$("close").addEventListener("click", () => panel.close());
$("file").addEventListener("change", async () => {
  const file = $("file").files[0];
  if (!file) return;
  try {
    if (file.size > 2_000_000) throw new Error("Datei zu groß (max. 2 MB).");
    const content = await file.text();
    if (content.length > 500_000) throw new Error("Datei enthält mehr als 500.000 Zeichen.");
    $("text").value = content;
    if (!$("input-name").value) $("input-name").value = file.name.slice(0, 80);
    formError();
  } catch (e) { formError(e.message); }
});
$("form").addEventListener("submit", async e => {
  e.preventDefault();
  $("submit").disabled = true;
  formError();
  try {
    const result = await request("/api/parse", { name: $("input-name").value.trim(), format: $("format").value, text: $("text").value });
    if (!result.entries.length) {
      formError("Keine lesbaren Ereignisse. " + (result.issues[0]?.reason || "Format prüfen."));
      return;
    }
    if (app.rows.length + result.entries.length > 10_000) throw new Error("Sitzungslimit: 10.000 Ereignisse. Bitte zuerst die Sitzung leeren.");
    reset(false);
    merge([result]);
    panel.close();
    flash(`${result.entries.length} importiert · ${result.rejected} übersprungen (max. 20 Hinweise).`, result.issues);
  } catch (e) { formError(e.message); }
  finally { $("submit").disabled = false; }
});
render();
