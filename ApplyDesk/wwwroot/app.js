const stages = [
  ["saved", "Gemerkt"], ["applied", "Beworben"], ["interview", "Gespräch"],
  ["offer", "Angebot"], ["closed", "Abgeschlossen"]
];
const labels = Object.fromEntries(stages);
const $ = (id) => document.getElementById(id);
const form = $("form");
const editor = $("editor");
const fields = form.elements;
const money = new Intl.NumberFormat("de-AT", { style: "currency", currency: "EUR", maximumFractionDigits: 0 });
const dateFormat = new Intl.DateTimeFormat("de-AT", { day: "numeric", month: "short" });
const timeFormat = new Intl.DateTimeFormat("de-AT", { dateStyle: "medium", timeStyle: "short" });
let jobs = [];
let editing = null;
let loading = true;
let busy = false;

function el(tag, className = "", value = "") {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (value) element.textContent = value;
  return element;
}

function localDate(date = new Date()) {
  const two = (n) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${two(date.getMonth() + 1)}-${two(date.getDate())}`;
}
function due(job) {
  return job.status !== "closed" && job.followUp && job.followUp <= localDate();
}

async function api(path, method = "GET", data = null) {
  const headers = { "X-ApplyDesk": "1" };
  if (data !== null) headers["Content-Type"] = "application/json";
  const response = await fetch(path, { method, headers, body: data === null ? null : JSON.stringify(data) });
  const result = response.headers.get("content-type")?.includes("json") ? await response.json() : null;
  if (!response.ok) {
    throw new Error(result?.errors ? Object.values(result.errors).flat().join(" ") :
      result?.message ?? `Aktion fehlgeschlagen (HTTP ${response.status}).`);
  }
  return result;
}

function status(text = "") {
  $("notice").textContent = text;
  $("notice").hidden = !text;
}

async function refresh() {
  const data = await api("/api/jobs");
  jobs = data;
  loading = false;
  render();
}

function card(job) {
  const article = el("article", "job");
  const button = el("button", "job-title", job.title);
  button.type = "button";
  button.addEventListener("click", () => openEditor(job));
  article.append(el("div", "company", job.company), button);
  if (job.location) article.append(el("p", "muted", job.location));
  if (job.notes) article.append(el("p", "job-notes", job.notes));
  const meta = el("div", "job-meta");
  if (job.importSource === "suggestion" && job.status === "saved")
    meta.append(el("span", "chip", "Stellenvorschlag"));
  if (job.salary !== null) meta.append(el("span", "chip", money.format(job.salary)));
  if (job.followUp) {
    const day = dateFormat.format(new Date(job.followUp + "T12:00:00"));
    meta.append(el("span", due(job) ? "chip urgent" : "chip", due(job) ?
      (job.followUp === localDate() ? "Heute fällig" : "Überfällig · " + day) : "Wiedervorlage · " + day));
  }
  if (job.url) {
    const link = el("a", "chip link", job.status === "saved" ? "Inserat öffnen ↗" : "Inserat ↗");
    link.href = job.url;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    meta.append(link);
  }
  if (meta.childElementCount) article.append(meta);
  if (job.status === "saved" && job.history.every(change => change.to === "saved")) {
    const appliedButton = el("button", "button secondary mark-applied", "✓ Als beworben markieren");
    appliedButton.type = "button";
    appliedButton.addEventListener("click", () => {
      if (!confirm("Hast du die Bewerbung bereits abgeschickt? ApplyDesk sendet nichts.")) return;
      void mutate(() => api(`/api/jobs/${job.id}/applied`, "POST"), "Als beworben markiert.");
    });
    article.append(appliedButton);
  }
  return article;
}

function render() {
  const metricData = [
    ["Stellen gesamt", jobs.length], ["Laufende Bewerbungen", jobs.filter(j => ["applied", "interview", "offer"].includes(j.status)).length],
    ["Gespräche", jobs.filter(j => j.status === "interview").length], ["Heute fällig / überfällig", jobs.filter(due).length]
  ];
  $("metrics").replaceChildren(...metricData.map(([label, count], i) => {
    const box = el("div", i === 3 && count ? "metric important" : "metric");
    box.append(el("span", "", label), el("strong", "", String(count)));
    return box;
  }));
  const search = $("search").value.trim().toLocaleLowerCase("de-AT");
  const terms = search.split(/\s+/).filter(Boolean);
  const filtered = jobs.filter(j =>
    (!$("due").checked || due(j)) &&
    terms.every(term => [j.title, j.company, j.location, j.notes].join(" ").toLocaleLowerCase("de-AT").includes(term))
  );
  $("empty").hidden = loading || !!jobs.length;
  $("board").hidden = loading || !jobs.length;
  $("board").replaceChildren(...stages.map(([id, label]) => {
    const selected = filtered.filter(job => job.status === id);
    const col = el("section", "column " + id);
    const heading = el("div", "column-head");
    heading.append(el("h3", "", label), el("span", "count", String(selected.length)));
    col.append(heading);
    col.append(...(selected.length ? selected.map(card) : [el("p", "no-cards", "Keine Stellen")]));
    return col;
  }));
}

function openEditor(job = null) {
  editing = job;
  form.reset();
  $("error").hidden = true;
  $("editor-title").textContent = job ? "Stelle bearbeiten" : "Stelle hinzufügen";
  $("remove").hidden = !job;
  $("timeline").hidden = !job;
  $("history").replaceChildren(...(job?.history ?? []).slice().reverse().map(change =>
    el("li", "", `${timeFormat.format(new Date(change.at))} · ${change.from ? labels[change.from] + " → " : ""}${labels[change.to]}`)));
  if (job) for (const key of ["company", "title", "location", "status", "salary", "followUp", "url", "notes"])
    fields.namedItem(key).value = job[key] ?? "";
  editor.showModal();
  fields.namedItem("company").focus();
}

async function mutate(action, message, inEditor = false) {
  if (busy) return;
  busy = true;
  $("save").disabled = $("remove").disabled = $("demo").disabled = true;
  if (inEditor) $("error").hidden = true;
  try {
    await action();
    if (inEditor) editor.close();
    try {
      await refresh();
      status(message);
    } catch {
      status(message + " Board konnte nicht aktualisiert werden. Bitte neu laden.");
    }
  } catch (error) {
    if (inEditor) {
      $("error").textContent = error.message;
      $("error").hidden = false;
    } else status(error.message);
  } finally {
    busy = false;
    $("save").disabled = $("remove").disabled = $("demo").disabled = false;
  }
}

for (const [id, label] of stages) fields.namedItem("status").add(new Option(label, id));
$("new").addEventListener("click", () => openEditor());
$("close").addEventListener("click", () => { if (!busy) editor.close(); });
editor.addEventListener("cancel", event => { if (busy) event.preventDefault(); });
$("search").addEventListener("input", render);
$("due").addEventListener("change", render);
$("demo").addEventListener("click", () => mutate(() => api("/api/demo", "POST"), "Fiktive Beispieldaten geladen."));
form.addEventListener("submit", event => {
  event.preventDefault();
  const data = Object.fromEntries(new FormData(form));
  data.salary = data.salary ? Number(data.salary) : null;
  data.followUp ||= null;
  const job = editing;
  mutate(() => api(job ? `/api/jobs/${job.id}` : "/api/jobs", job ? "PUT" : "POST", data), "Stelle gespeichert.", true);
});
$("remove").addEventListener("click", () => {
  if (editing && confirm(`„${editing.title}“ endgültig löschen?`))
    mutate(() => api(`/api/jobs/${editing.id}`, "DELETE"), "Stelle gelöscht.", true);
});
refresh().catch(error => status("Board konnte nicht geladen werden: " + error.message));

let lastImport;
async function syncStatus(check = false) {
  const snapshot = await api(check ? "/api/sync/check" : "/api/sync/status", check ? "POST" : "GET");
  const checked = snapshot.lastImport ? " Letzte Übernahme: " +
    timeFormat.format(new Date(snapshot.lastImport)) + "." : "";
  const duplicates = snapshot.duplicateCount ? " Bereits vorhanden: " + snapshot.duplicateCount + "." : "";
  $("sync-status").textContent = snapshot.message + duplicates + checked;
  if (!busy && (check || (snapshot.lastImport && snapshot.lastImport !== lastImport))) await refresh();
  if (!busy) lastImport = snapshot.lastImport;
}
async function showSync(check = false) {
  if (check) $("sync").disabled = true;
  try { await syncStatus(check); }
  catch { $("sync-status").textContent = "Importstatus konnte nicht geladen werden."; }
  finally { if (check) $("sync").disabled = false; }
}
$("sync").addEventListener("click", () => void showSync(true));
void showSync();
setInterval(() => { if (!document.hidden && !busy) void showSync(); }, 12000);
document.addEventListener("visibilitychange", () => { if (!document.hidden && !busy) void showSync(); });
