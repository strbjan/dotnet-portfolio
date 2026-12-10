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
let activeView = "new";
let selectedSuggestion = null;
let suggestionSort = "latest";
let instantJob = null;
let instantBusy = false;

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
    article.append(markAppliedButton(job));
  }
  return article;
}

function render() {
  renderSuggestions();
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

function markAppliedButton(job, className = "button secondary mark-applied") {
  const button = el("button", className, "✓ Als beworben markieren");
  button.type = "button";
  button.addEventListener("click", () => {
    if (!confirm("Hast du die Bewerbung bereits abgeschickt? ApplyDesk sendet nichts.")) return;
    void mutate(() => api(`/api/jobs/${job.id}/applied`, "POST"), "Als beworben markiert.");
  });
  return button;
}

function dateDiscovered(job) {
  return new Date(job.discoveredAt || job.history[0]?.at || job.updatedAt);
}

function fit(value, short = false) {
  if (!Number.isInteger(value) || value < 1 || value > 5)
    return el("span", "fit-missing", "Noch nicht bewertet");
  const box = el("span", "fit-score");
  const description = `${value} von 5 Sternen: geschätzte Profilpassung`;
  const filled = el("span", "fit-solid", "★".repeat(value));
  const empty = el("span", "fit-empty", "☆".repeat(5 - value));
  filled.setAttribute("aria-hidden", "true");
  empty.setAttribute("aria-hidden", "true");
  box.append(filled, empty, el("span", short ? "sr-only" : "fit-label", short ? description : `${value}/5 Profilpassung`));
  if (!short) box.setAttribute("aria-label", description);
  return box;
}

function detailsList(title, values, tone = "") {
  const block = el("section", "detail-box " + tone);
  block.append(el("h3", "", title));
  if (!values?.length) {
    block.append(el("p", "detail-missing", "Noch nicht erfasst."));
    return block;
  }
  const ul = el("ul", "");
  values.forEach(value => ul.append(el("li", "", value)));
  block.append(ul);
  return block;
}

function renderSuggestionDetail(job) {
  const detail = $("suggestion-detail");
  if (!job) {
    detail.replaceChildren(
      el("div", "eyebrow", "DEIN NÄCHSTER SCHRITT"),
      el("h3", "detail-title", "Keine Stellen in dieser Ansicht"),
      el("p", "detail-muted", jobs.some(isCandidate)
        ? "Ändere die Suche oder den Filter, um mehr Vorschläge zu sehen."
        : "Sobald neue Vorschläge importiert werden, findest du sie hier. Abgeschickte Bewerbungen bleiben im Tab Bewerbungen."));
    return;
  }
  const data = job.assessment ?? {};
  const head = el("header", "detail-header");
  head.append(el("div", "eyebrow", job.company), el("h3", "detail-title", job.title),
    el("p", "detail-muted", [job.location, "Gefunden " + timeFormat.format(dateDiscovered(job))].filter(Boolean).join(" · ")));
  const rating = el("section", "assessment");
  rating.append(el("div", "eyebrow", data.source === "instant" ? "LOKALE SOFORTANALYSE" : "MEINE EINSCHÄTZUNG"), fit(data.fitStars),
    el("p", "", data.fitReason || "Für diesen Vorschlag ist noch keine Begründung hinterlegt."),
    el("small", "", "Passung zu deinem Profil, keine Vorhersage einer Zusage."));
  const actions = el("div", "detail-actions");
  if (job.url) {
    const link = el("a", "button primary", "Originalinserat öffnen ↗");
    link.href = job.url;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    actions.append(link);
  }
  if (job.history.every(change => change.to === "saved"))
    actions.append(markAppliedButton(job, "button secondary"));
  const manage = el("button", "button secondary", "Im Board bearbeiten");
  manage.type = "button";
  manage.addEventListener("click", () => openEditor(job));
  actions.append(manage);
  if (!data.fitStars || data.source === "instant") {
    const analyze = el("button", "button primary", data.fitStars ? "Neu analysieren" : "Jetzt analysieren");
    analyze.type = "button";
    analyze.disabled = instantBusy;
    analyze.addEventListener("click", () => void runInstant(job, "", analyze));
    actions.prepend(analyze);
    const paste = el("button", "button secondary", "Inseratstext einfügen");
    paste.type = "button";
    paste.addEventListener("click", () => openInstant(job, "Der Abgleich läuft direkt auf diesem Gerät."));
    actions.append(paste);
  }
  const items = [head, actions, rating];
  const summary = data.summary || (job.notes && !data.requirements?.length ? job.notes : "");
  if (summary) {
    const box = el("section", "detail-box summary");
    box.append(el("h3", "", "Auf einen Blick"), el("p", "", summary));
    items.push(box);
  }
  items.push(detailsList("Das verlangt die Stelle", data.requirements));
  const context = el("div", "detail-context");
  context.append(detailsList("Was für dich spricht", data.strengths, "positive"),
    detailsList("Lücken & offene Fragen", data.gaps, "caution"));
  items.push(context);
  detail.replaceChildren(...items);
}

function isCandidate(job) {
  return job.status === "saved" && (job.importSource === "suggestion" || /^https:\/\//i.test(job.url || ""));
}

function compareSuggestions(a, b, mode) {
  const score = job => job.assessment?.fitStars || 0;
  return (mode === "rating" ? score(b) - score(a) : 0)
    || dateDiscovered(b) - dateDiscovered(a) || a.title.localeCompare(b.title, "de-AT");
}
function setSuggestionSort(mode) {
  suggestionSort = mode;
  $("sort-by-stars").setAttribute("aria-pressed", String(mode === "rating"));
  $("sort-by-new").setAttribute("aria-pressed", String(mode === "latest"));
  renderSuggestions();
}
function renderSuggestions() {
  const candidates = jobs.filter(isCandidate);
  $("new-tab-count").textContent = String(candidates.length);
  const search = $("suggestion-search").value.trim().toLocaleLowerCase("de-AT");
  const minFit = Number($("min-fit").value);
  const score = job => job.assessment?.fitStars || 0;
  const results = candidates.filter(job =>
    (minFit === -1 ? !score(job) : score(job) >= minFit) &&
    search.split(/\s+/).every(term => [job.company, job.title, job.location,
      ...(job.assessment?.requirements || [])].join(" ").toLocaleLowerCase("de-AT").includes(term))
  );
  results.sort((a, b) => compareSuggestions(a, b, suggestionSort));
  if (!results.some(job => job.id === selectedSuggestion)) selectedSuggestion = results[0]?.id ?? null;
  const list = $("suggestion-list");
  list.replaceChildren(el("p", "suggestion-counter", loading ? "Stellen werden geladen …" :
     `${results.length} ${results.length === 1 ? "Stelle" : "Stellen"}`));
  for (const job of results) {
    const button = el("button", "suggestion-entry");
    button.type = "button";
    button.dataset.id = job.id;
    button.setAttribute("aria-pressed", String(job.id === selectedSuggestion));
    button.append(el("span", "suggestion-company", job.company), el("strong", "suggestion-title", job.title),
      el("span", "suggestion-meta", [job.location, dateFormat.format(dateDiscovered(job))].filter(Boolean).join(" · ")),
      fit(score(job), true));
    button.addEventListener("click", () => {
      selectedSuggestion = job.id;
      for (const entry of list.querySelectorAll("button")) entry.setAttribute("aria-pressed", String(entry.dataset.id === job.id));
      renderSuggestionDetail(job);
      if (matchMedia("(max-width: 760px)").matches) {
        $("suggestion-detail").focus({preventScroll:true});
        $("suggestion-detail").scrollIntoView({block:"start"});
      }
    });
    list.append(button);
  }
  renderSuggestionDetail(results.find(job => job.id === selectedSuggestion));
}

function switchView(view, focus = false) {
  activeView = view;
  for (const name of ["new", "board"]) {
    const tab = $("tab-" + name);
    const selected = name === activeView;
    tab.setAttribute("aria-selected", String(selected));
    tab.tabIndex = selected ? 0 : -1;
    $(name + "-panel").hidden = !selected;
    if (selected && focus) tab.focus();
  }
}

for (const name of ["new", "board"]) {
  const tab = $("tab-" + name);
  tab.addEventListener("click", () => switchView(name));
  tab.addEventListener("keydown", event => {
    const destinations = {Home:"new", End:"board", ArrowLeft:name === "new"? "board":"new",
      ArrowRight:name === "new"? "board":"new"};
    if (!destinations[event.key]) return;
    event.preventDefault();
    switchView(destinations[event.key], true);
  });
}
$("suggestion-search").addEventListener("input", renderSuggestions);
$("min-fit").addEventListener("change", renderSuggestions);
$("sort-by-stars").addEventListener("click", () => setSuggestionSort("rating"));
$("sort-by-new").addEventListener("click", () => setSuggestionSort("latest"));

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
  mutate(async () => {
    const saved = await api(job ? `/api/jobs/${job.id}` : "/api/jobs", job ? "PUT" : "POST", data);
    if (isCandidate(saved)) {
      selectedSuggestion = saved.id;
      $("suggestion-search").value = "";
      $("min-fit").value = "0";
      switchView("new");
    }
  }, "Stelle gespeichert.", true);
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

let latestRating;
let checkingRatings = false;
async function showRatings(queue = false) {
  if (checkingRatings) return;
  checkingRatings = true;
  const button = $("rating-request");
  if (queue) button.disabled = true;
  try {
    const snapshot = await api(queue ? "/api/ratings/request" : "/api/ratings/status", queue ? "POST" : "GET");
    const counts = [];
    if (snapshot.newlyQueued) counts.push(`${snapshot.newlyQueued} lokal vorgemerkt.`);
    if (snapshot.pending) counts.push(`${snapshot.pending} warten auf die nächste Prüfung.`);
    if (snapshot.requestable) counts.push(`${snapshot.requestable} ohne Anfrage.`);
    if (snapshot.problem) counts.push(snapshot.problem);
    if (!counts.length) counts.push("Keine offenen Bewertungen für gemerkte Stellen mit HTTPS-Inserat.");
    if (snapshot.pending) counts.push("Rückmeldungen sind nicht sofort verfügbar.");
    $("rating-status").textContent = counts.join(" ");
    button.disabled = !snapshot.requestable;
    if (!busy && snapshot.latestApplied && latestRating !== snapshot.latestApplied) {
      await refresh();
      latestRating = snapshot.latestApplied;
    }
  } catch {
    $("rating-status").textContent = "Bewertungsstatus konnte nicht geladen werden.";
    button.disabled = false;
  } finally { checkingRatings = false; }
}
$("rating-request").addEventListener("click", () => void showRatings(true));
void showRatings();
setInterval(() => { if (!document.hidden && !busy) void showRatings(); }, 12000);
document.addEventListener("visibilitychange", () => { if (!document.hidden && !busy) void showRatings(); });


const instantProfile = $("instant-profile-form");
const instantFallback = $("instant-fallback");
const instantForm = $("instant-fallback-form");
function showFitProfile(data) {
  instantProfile.elements.skills.value = data.skills;
  instantProfile.elements.locations.value = data.locations;
}
void api("/api/ratings/profile").then(showFitProfile).catch(() => {
  $("instant-profile-status").textContent = "Profil konnte nicht geladen werden.";
});
instantProfile.addEventListener("submit", async event => {
  event.preventDefault();
  try {
    showFitProfile(await api("/api/ratings/profile", "PUT", Object.fromEntries(new FormData(instantProfile))));
    $("instant-profile-status").textContent = "Profil auf diesem Gerät gespeichert.";
  } catch (error) { $("instant-profile-status").textContent = error.message; }
});
function openInstant(job, message) {
  instantJob = job;
  $("instant-fallback-status").textContent = message;
  if (!instantFallback.open) { instantForm.reset(); instantFallback.showModal(); }
  instantForm.elements.text.focus();
}
async function runInstant(job, text, button) {
  if (instantBusy) return;
  instantBusy = true;
  button.disabled = true;
  if (!text) status("Inserat wird geladen und lokal analysiert …");
  try {
    await api(`/api/jobs/${job.id}/analyze`, "POST", { text });
    if (instantFallback.open) instantFallback.close();
    $("min-fit").value = "0";
    selectedSuggestion = job.id;
    await refresh();
    status("Sofortanalyse gespeichert.");
  } catch (error) {
    if (error.message.includes("zuerst dein Profil")) {
      if (instantFallback.open) instantFallback.close();
      $("instant-profile").open = true;
      $("instant-profile-status").textContent = error.message;
      instantProfile.elements.skills.focus();
    } else openInstant(job, error.message);
    status(error.message);
  } finally {
    instantBusy = false;
    button.disabled = false;
    const rendered = $("suggestion-detail").querySelector("button");
    if (rendered?.textContent?.includes("analysieren")) rendered.disabled = false;
  }
}
instantForm.addEventListener("submit", event => {
  event.preventDefault();
  if (instantJob) void runInstant(instantJob, instantForm.elements.text.value, event.submitter || instantForm.querySelector('button[type="submit"]'));
});
$("instant-fallback-close").addEventListener("click", () => { if (!instantBusy) instantFallback.close(); });
instantFallback.addEventListener("cancel", event => { if (instantBusy) event.preventDefault(); });
