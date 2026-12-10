const $ = id => document.getElementById(id);
let library = [], loaded = false, busy = false, editingCover, coverRevision = 0, searchingCovers = null;
let layout = "shelf", visibleCovers = 36;
let binRows = [], binIndex = 0, binKey, gesture;
let binItems = new Map();
let autoAfterImport = false, preferencesReady = false, savingPreference = false;
const monthLabel = new Intl.DateTimeFormat("de-AT", {year:"numeric", month:"long", timeZone:"UTC"});

function element(tag, classes, content) {
  const node = document.createElement(tag);
  node.className = classes;
  node.textContent = content;
  return node;
}

async function request(path = "", method = "GET", data = null, signal = undefined) {
  const headers = {"X-Crate-Index":"1"};
  if (data) headers["Content-Type"] = "application/json";
  const response = await fetch("/api/collection" + path, { method, headers, signal, body:data ? JSON.stringify(data) : null });
  const result = response.headers.get("content-type")?.includes("json") ? await response.json() : null;
  if (!response.ok) throw new Error(result?.message ?? `Aktion fehlgeschlagen (HTTP ${response.status}).`);
  return result;
}

function status(message, problem = false) {
  $("collection-message").classList.toggle("problem", problem);
  $("collection-message").textContent = message;
  $("collection-message").hidden = !message;
}

function render() {
  const dated = library.filter(x => x.purchaseMonth);
  $("collection-count").textContent = `${library.length} ${library.length === 1 ? "Platte" : "Platten"}`;
  $("collection-month-count").textContent = `${dated.length} mit Kaufmonat`;
  $("clear-collection").hidden = library.length === 0;
  setButtons(busy);
  const query = $("collection-search").value.toLocaleLowerCase("de-AT").trim().split(/\s+/).filter(Boolean);
  const groups = new Map();
  for (const row of library) {
    const haystack = [row.artist, row.title, row.label, row.catalog, row.format, row.folder, row.purchaseMonth]
      .join(" ").toLocaleLowerCase("de-AT");
    if (!query.every(word => haystack.includes(word))) continue;
    if (!groups.has(row.purchaseMonth)) groups.set(row.purchaseMonth, []);
    groups.get(row.purchaseMonth).push(row);
  }
  $("collection-shelf").hidden = layout !== "shelf";
  $("collection-bin").hidden = layout !== "bin";
  $("collection-groups").hidden = layout !== "archive";
  if (layout === "shelf") {
    renderShelf(Array.from(groups.values()).flat());
    return;
  }
  if (layout === "bin") { updateBin(Array.from(groups.values()).flat()); return; }
  $("collection-groups").replaceChildren(...Array.from(groups, ([month, rows]) => {
    const section = element("section", "month-group", "");
    const header = element("header", "month-head", "");
    const name = month ? monthLabel.format(new Date(month + "-01T00:00:00Z")) : "Kaufmonat unbekannt";
    header.append(element("h3", "", name), element("span", "mono", String(rows.length)));
    section.append(header, ...rows.map(row => {
      const record = element("article", "library-record", "");
      const title = element("div", "library-titles", "");
      title.append(element("strong", "", row.title), element("p", "", row.artist));
      const parts = [row.label, row.catalog, row.released === "0" ? "" : row.released, row.format].filter(Boolean);
      const edit = element("button", "action compact cover-action", row.hasCover ? "Cover ändern" : "+ Cover");
      edit.type = "button";
      edit.setAttribute("aria-label", `Cover für ${row.title} verwalten`);
      edit.addEventListener("click", () => openCover(row));
      record.append(thumbnail(row), title, element("p", "library-edition", parts.join(" · ")), edit);
      return record;
    }));
    return section;
  }));
  if (!groups.size) $("collection-groups").append(element("p", "blank collection-blank", library.length ?
    "Keine Platte gefunden." : "Noch keine Platten importiert."));
}

function renderShelf(rows) {
  $("collection-cover-grid").replaceChildren(...rows.slice(0, visibleCovers).map(row => {
    const card = element("article", "shelf-card", "");
    const cover = element("button", "shelf-art", "");
    cover.type = "button";
    cover.setAttribute("aria-label", `Cover für ${row.title} verwalten`);
    cover.title = row.hasCover ? "Cover ändern" : "Cover hinzufügen";
    cover.append(thumbnail(row), element("span", "shelf-edit mono", row.hasCover ? "Cover ändern" : "+ Cover"));
    cover.addEventListener("click", () => openCover(row));
    const label = element("div", "shelf-caption", "");
    label.append(element("strong", "", row.title), element("p", "", row.artist));
    card.append(cover, label);
    return card;
  }));
  if (!rows.length) $("collection-cover-grid").append(element("p", "blank collection-blank", library.length ?
    "Keine Platte gefunden." : "Noch keine Platten im Regal. Füge eine Platte hinzu oder importiere deine Sammlung."));
  $("shelf-more").hidden = visibleCovers >= rows.length;
}

function setLayout(next) {
  layout = next;
  $("layout-shelf").setAttribute("aria-pressed", String(next === "shelf"));
  $("layout-bin").setAttribute("aria-pressed", String(next === "bin"));
  $("layout-archive").setAttribute("aria-pressed", String(next === "archive"));
  $("collection-layout-title").textContent = next === "shelf" ? "Coverregal" : next === "bin" ? "Plattenkarussell" : "Platten nach Kaufmonat";
  render();
}


function updateBin(rows) {
  binRows = rows;
  const found = rows.findIndex(row => row.key === binKey);
  binIndex = found >= 0 ? found : 0;
  renderBin();
}

function renderBin() {
  const count = binRows.length;
  const current = binRows[binIndex];
  const keep = new Set();
  if (current) binKey = current.key;
  $("bin-title").textContent = current?.title ?? (library.length ? "Keine Platte gefunden." : "Noch keine Platten im Regal.");
  $("bin-artist").textContent = current?.artist ?? "";
  const parts = current ? [
    ["Label", current.label], ["Katalognr.", current.catalog],
    ["Ausgabe", current.released && current.released !== "0" ? current.released : ""],
    ["Format", current.format], ["Kaufmonat", current.purchaseMonth ? monthLabel.format(new Date(current.purchaseMonth + "-01T00:00:00Z")) : "Unbekannt"]
  ].filter(([,v])=>v) : [];
  $("bin-metadata").replaceChildren(...parts.map(([k,v])=>{
    const row=element("div","","");
    row.append(element("dt","mono",k),element("dd","",v));
    return row;
  }));
  $("bin-edit").hidden = !current;
  $("bin-prev").disabled = $("bin-next").disabled = count < 2;
  $("bin-position").textContent = current ? `${binIndex+1} / ${count} · ${current.title}` : "0 / 0";
  for (let d=-3; d<=3; d++) {
    if (!count || Math.abs(d) > Math.floor(count/2) || (count % 2 === 0 && d === count/2)) continue;
    const row = binRows[(binIndex+d+count)%count];
    keep.add(row.key);
    let item = binItems.get(row.key);
    if (!item || item.revision !== coverRevision) {
      item?.node.remove();
      const node = element("div","bin-sleeve","");
      node.append(thumbnail(row),element("span","bin-sleeve-title mono",row.title));
      item = {node,revision:coverRevision};
      binItems.set(row.key,item);
      $("bin-covers").append(node);
    }
    const a = Math.abs(d);
    const style = item.node.style;
    style.setProperty("--lane", String(d));
    style.setProperty("--curve", String(a));
    style.setProperty("--lift", d === 0 ? "-20px" : "0px");
    style.zIndex = String(12-a);
    item.node.classList.toggle("bin-selected",d===0);
  }
  for(const [key,item] of binItems) if(!keep.has(key)){item.node.remove();binItems.delete(key);}
}

function stepBin(delta) {
  const count = binRows.length;
  if (count < 2) return;
  binIndex = (binIndex + delta + count) % count;
  renderBin();
}

const binViewport = $("bin-viewport");
$("bin-prev").addEventListener("click", () => stepBin(-1));
$("bin-next").addEventListener("click", () => stepBin(1));
$("bin-edit").addEventListener("click", () => { if (binRows[binIndex]) openCover(binRows[binIndex]); });
binViewport.addEventListener("keydown", event => {
  if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
    event.preventDefault();
    stepBin(event.key === "ArrowRight" ? 1 : -1);
  } else if (binRows.length && (event.key === "Home" || event.key === "End")) {
    event.preventDefault();
    binIndex = event.key === "Home" ? 0 : binRows.length-1;
    renderBin();
  }
});
binViewport.addEventListener("pointerdown", event => {
  if (binRows.length < 2 || !event.isPrimary || (event.pointerType === "mouse" && event.button !== 0)) return;
  gesture = {id:event.pointerId,x:event.clientX,y:event.clientY,delta:0,horizontal:false};
  binViewport.setPointerCapture(event.pointerId);
});
binViewport.addEventListener("pointermove", event => {
  if (gesture?.id !== event.pointerId) return;
  const delta=event.clientX-gesture.x, vertical=event.clientY-gesture.y;
  if (!gesture.horizontal && Math.abs(delta)>10 && Math.abs(delta)>Math.abs(vertical)) gesture.horizontal=true;
  if (!gesture.horizontal) return;
  gesture.delta=delta;
  binViewport.style.setProperty("--drag", Math.min(42,Math.max(-42,delta/3))+"px");
});
function endGesture(event,complete) {
  if (gesture?.id !== event.pointerId) return;
  const drag = gesture;
  gesture=undefined;
  binViewport.style.removeProperty("--drag");
  if (complete && drag.horizontal && Math.abs(drag.delta)>=30) stepBin(drag.delta<0?1:-1);
}
binViewport.addEventListener("pointerup", event => endGesture(event,true));
binViewport.addEventListener("pointercancel", event => endGesture(event,false));
binViewport.addEventListener("lostpointercapture", event => endGesture(event,false));

async function load() {
  library = await request();
  loaded = true;
  render();
}

async function select(collection) {
  $("show-wishlist").setAttribute("aria-pressed", String(!collection));
  $("show-collection").setAttribute("aria-pressed", String(collection));
  $("wishlist-view").hidden = collection;
  $("collection-view").hidden = !collection;
  if (collection && !loaded) {
    try { await load(); }
    catch (error) { status(error.message, true); }
  }
}

async function mutate(action) {
  if (busy) return;
  busy = true;
  setButtons(true);
  status("");
  try {
    await action();
  } catch (error) { status(error.message, true); }
  finally {
    busy = false;
    setButtons(false);
  }
}

$("show-wishlist").addEventListener("click", () => select(false));
$("show-collection").addEventListener("click", () => select(true));
$("open-shelf").addEventListener("click", () => select(true));
$("layout-bin").addEventListener("click", () => setLayout("bin"));
$("layout-shelf").addEventListener("click", () => setLayout("shelf"));
$("layout-archive").addEventListener("click", () => setLayout("archive"));
$("shelf-more").addEventListener("click", () => { visibleCovers += 36; render(); });
$("collection-search").addEventListener("input", () => { visibleCovers = 36; render(); });
$("collection-form").addEventListener("submit", event => {
  event.preventDefault();
  let startAfterImport = false;
  mutate(async () => {
    const file = $("collection-file").files[0];
    if (!file) throw new Error("Wähle zuerst eine CSV-Datei aus.");
    if (file.size > 1_048_576) throw new Error("Die CSV-Datei darf maximal 1 MiB groß sein.");
    const result = await request("/import", "POST", {csv: await file.text()});
    const message = `Import: ${result.added} neu, ${result.updated} aktualisiert, ${result.unchanged} unverändert.` +
      (result.duplicates ? ` Mehrfache Pressungen in dieser CSV: ${result.duplicates}.` : "");
    $("collection-form").reset();
    try {
      await load();
      status(message);
      startAfterImport = autoAfterImport;
    } catch { status(message + " Ansicht konnte nicht aktualisiert werden. Bitte neu laden.", true); }
  }).then(() => { if (startAfterImport) findCovers(); });
});
$("clear-collection").addEventListener("click", () => {
  if (!confirm("Alle importierten Platten aus der lokalen Sammlung entfernen? Dein Wunschregal bleibt erhalten.")) return;
  mutate(async () => {
    await request("", "DELETE");
    await load();
    status("Sammlung geleert. Dein Wunschregal ist unverändert.");
  });
});

const coverPath = row => "/" + encodeURIComponent(row.key) + "/cover";

function thumbnail(row, large = false) {
  const box = element("div", large ? "collection-art large" : "collection-art", "");
  // Decorative: the album title is always displayed as text next to the cover.
  box.setAttribute("aria-hidden", "true");
  if (row.hasCover) {
    const image = element("img", "", "");
    image.src = "/api/collection" + coverPath(row) + "?v=" + coverRevision;
    image.alt = "";
    image.loading = large ? "eager" : "lazy";
    image.addEventListener("error", () => image.remove(), {once:true});
    box.append(image);
  }
  return box;
}

function openCover(row) {
  editingCover = row;
  $("cover-form").reset();
  $("cover-error").hidden = true;
  $("remove-cover").hidden = !row.hasCover;
  const summary = element("div", "", "");
  summary.append(element("strong", "", row.title), element("p", "", row.artist));
  if (/^[1-9][0-9]*$/.test(row.releaseId)) {
    const release = element("a", "cover-discogs", "Auf Discogs öffnen ↗");
    release.href = "https://www.discogs.com/release/" + row.releaseId;
    release.target = "_blank";
    release.rel = "noopener noreferrer";
    summary.append(release);
  }
  $("cover-preview").replaceChildren(thumbnail(row, true), summary);
  $("cover-modal").showModal();
}

function setButtons(disabled) {
  for (const id of ["save-cover", "remove-cover"]) $(id).disabled = disabled;
  for (const id of ["collection-import", "clear-collection"])
    $(id).disabled = disabled || !!searchingCovers || savingPreference;
  $("auto-covers-on-import").disabled = disabled || !!searchingCovers || !preferencesReady || savingPreference;
  $("find-covers").disabled = disabled || !!searchingCovers || !library.some(row => !row.hasCover);
  $("stop-covers").hidden = !searchingCovers;
}

async function changeCover(action, success) {
  if (busy) return;
  busy = true;
  setButtons(true);
  $("cover-error").hidden = true;
  try {
    await action();
    coverRevision++;
    $("cover-modal").close();
    try { await load(); status(success); }
    catch { status(success + " Ansicht konnte nicht aktualisiert werden. Bitte neu laden.", true); }
  } catch (error) {
    $("cover-error").textContent = error.message;
    $("cover-error").hidden = false;
  } finally {
    busy = false;
    setButtons(false);
  }
}

$("cover-close").addEventListener("click", () => { if (!busy) $("cover-modal").close(); });
$("cover-modal").addEventListener("cancel", event => { if (busy) event.preventDefault(); });
$("cover-form").addEventListener("submit", event => {
  event.preventDefault();
  const row = editingCover;
  changeCover(async () => {
    const file = $("cover-file").files[0];
    if (!file) throw new Error("Wähle zuerst eine Coverdatei aus.");
    if (file.size > 5 * 1024 * 1024) throw new Error("Das Cover darf höchstens 5 MiB groß sein.");
    const response = await fetch("/api/collection" + coverPath(row), {
      method:"POST", headers:{"X-Crate-Index":"1","Content-Type":"application/octet-stream"}, body:file
    });
    if (!response.ok) {
      const problem = response.headers.get("content-type")?.includes("json") ? await response.json() : null;
      throw new Error(problem?.message ?? `Cover konnte nicht gespeichert werden (HTTP ${response.status}).`);
    }
  }, "Cover lokal gespeichert.");
});

$("remove-cover").addEventListener("click", () => {
  const row = editingCover;
  if (!confirm(`Cover von „${row.title}“ entfernen? Die Platte bleibt in der Sammlung.`)) return;
  changeCover(() => request(coverPath(row), "DELETE"), "Cover entfernt.");
});

async function loadCoverPreference() {
  try {
    const preference = await request("/cover-preferences");
    autoAfterImport = preference.autoAfterImport === true;
    $("auto-covers-on-import").checked = autoAfterImport;
    preferencesReady = true;
  } catch {
    // Degrade to explicit lookup only if private settings cannot be read.
    autoAfterImport = false;
  } finally { setButtons(busy); }
}

$("auto-covers-on-import").addEventListener("change", async event => {
  if (!preferencesReady || savingPreference) return;
  savingPreference = true;
  setButtons(busy);
  try {
    const preference = await request("/cover-preferences", "PUT", {autoAfterImport:event.target.checked});
    autoAfterImport = preference.autoAfterImport === true;
  } catch { status("Automatische Suche nach dem Import konnte nicht gespeichert werden.", true); }
  finally {
    $("auto-covers-on-import").checked = autoAfterImport;
    savingPreference = false;
    setButtons(busy);
  }
});
loadCoverPreference();
$("find-covers").addEventListener("click", findCovers);
$("stop-covers").addEventListener("click", () => searchingCovers?.abort());

async function findCovers() {
  if (busy || searchingCovers) return;
  const missing = library.filter(row => !row.hasCover);
  if (!missing.length) return;
  const search = new AbortController();
  searchingCovers = search;
  setButtons(false);
  $("auto-progress").hidden = false;
  const meter = $("cover-meter");
  const message = $("auto-cover-status");
  meter.max = missing.length;
  meter.value = 0;
  let found = 0, skipped = 0, failed = 0, complete = 0, consecutiveErrors = 0;
  function summary() {
    return `${complete} / ${missing.length} geprüft · ${found} gefunden · ${skipped} ohne eindeutiges Cover` +
      (failed ? ` · ${failed} vorübergehend nicht verfügbar` : "");
  }
  message.textContent = summary();
  try {
    for (const row of missing) {
      if (search.signal.aborted) break;
      try {
        const {status} = await request(coverPath(row) + "/resolve", "POST", null, search.signal);
        if (status === "found") { found++; consecutiveErrors = 0; }
        else if (status === "cached") { consecutiveErrors = 0; }
        else if (["unmatched", "ambiguous", "unavailable"].includes(status)) { skipped++; consecutiveErrors = 0; }
        else { failed++; consecutiveErrors++; }
      } catch {
        if (search.signal.aborted) break;
        failed++;
        consecutiveErrors++;
      }
      meter.value = ++complete;
      message.textContent = summary();
      if (consecutiveErrors >= 3) break;
    }
  } finally {
    let end = search.signal.aborted ? " · Suche gestoppt." :
      complete < missing.length ? " · Suche wegen vorübergehender Fehler pausiert." : " · Fertig.";
    coverRevision++;
    try { await load(); } catch { end += " Ansicht konnte nicht aktualisiert werden."; }
    searchingCovers = null;
    setButtons(busy);
    message.textContent = summary() + end;
  }
}

document.addEventListener("crate-collection-added", async event => {
  const row = event.detail;
  const message = `„${row.title}“ zur Sammlung hinzugefügt.`;
  $("collection-search").value = "";
  coverRevision++;
  try { await load(); status(message); }
  catch { status(message + " Ansicht konnte nicht aktualisiert werden.", true); }
});
