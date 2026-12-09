const $ = id => document.getElementById(id);
const labelDate = new Intl.NumberFormat("de-AT", { style: "currency", currency: "EUR", minimumFractionDigits: 2 });
const grades = ["M", "NM", "VG+", "VG", "G+", "G", "F", "P", "?"];
const artwork = new Set(["sun", "wave", "grid", "groove"]);
const dialog = $("modal"), form = $("form");
let records = [], current, ready = false, busy = false, setup, minimum = "";
let wishlistSearch = null, wishlistCoverRevision = 0;

const money = cents => labelDate.format(cents / 100);
const editMoney = value => (value / 100).toFixed(2).replace(".", ",");
const ordinal = value => String(value).padStart(2, "0");
const folded = value => value.toLocaleLowerCase("de-AT").normalize("NFD").replace(/\p{Diacritic}/gu, "");
const rowFor = () => records.find(r => r.id === current);

function node(tag, name = "", text = "") {
  const result = document.createElement(tag);
  if (name) result.className = name;
  result.textContent = text;
  return result;
}

function control(name, text, callback, label) {
  const button = node("button", name, text);
  button.type = "button";
  if (label) { button.title = label; button.setAttribute("aria-label", label); }
  button.addEventListener("click", callback);
  return button;
}

function img(record) {
  const result = node("img", "cover");
  result.alt = "";
  const fallback = "/art/" + (artwork.has(record.art) ? record.art : "groove") + ".svg";
  result.src = record.hasAlbumCover ? `/api/records/${record.id}/cover?v=${wishlistCoverRevision}` : fallback;
  if (record.hasAlbumCover) result.addEventListener("error", () => { result.src = fallback; }, {once:true});
  result.width = result.height = 52;
  return result;
}

function cents(value, name) {
  const match = /^(\d{1,7})(?:[,.](\d{1,2}))?$/.exec(String(value ?? "").trim());
  if (!match) throw new Error(`${name}: Bitte einen Betrag wie 49,90 eingeben.`);
  const result = Number(match[1]) * 100 + Number((match[2] ?? "").padEnd(2, "0"));
  if (result > 100_000_000) throw new Error(`${name}: Maximal 1.000.000 €.`);
  return result;
}

function preview() {
  const target = $("offer-preview");
  if (!target) return;
  try {
    const total = cents(form.elements.price.value, "Plattenpreis") + cents(form.elements.shipping.value, "Versand");
    const delta = setup.record.budget - total;
    target.textContent = `Gesamt: ${money(total)} · ${budgetDelta(delta)}`;
  } catch {
    target.textContent = "Gesamtpreis erscheint, sobald beide Beträge eingetragen sind.";
  }
}

function budgetDelta(delta) {
  return delta > 0 ? `${money(delta)} unter Budget` : delta < 0 ?
    `${money(-delta)} über Budget` : "Genau im Budget";
}

async function api(path, method = "GET", data, signal) {
  const headers = { "X-Crate-Index": "1" };
  if (data) headers["Content-Type"] = "application/json";
  const response = await fetch("/api/" + path, { method, headers, signal, body: data ? JSON.stringify(data) : undefined });
  const result = response.headers.get("content-type")?.includes("json") ? await response.json() : null;
  if (!response.ok) throw new Error(result?.message ?? `Aktion fehlgeschlagen (HTTP ${response.status}).`);
  return result;
}

function notice(target, message) {
  target.hidden = !message;
  target.textContent = message;
}

async function load(preferred = current) {
  records = await api("records");
  current = records.some(r => r.id === preferred) ? preferred : records[0]?.id;
  ready = true;
  render();
}

function render() {
  const total = records.reduce((sum, record) => sum + record.offers.length, 0);
  $("record-count").textContent = ordinal(records.length) + (records.length === 1 ? " Platte" : " Platten");
  $("offer-count").textContent = ordinal(total) + (total === 1 ? " Angebot" : " Angebote");
  $("empty").hidden = !ready || records.length !== 0;
  $("desk").hidden = !ready || records.length === 0;
  refreshWishlistCoverControls();
  renderCatalog();
  const record = rowFor();
  if (record) renderDetail(record);
  else $("detail").replaceChildren();
}

function renderCatalog() {
  const query = folded($("search").value.trim()).split(/\s+/).filter(Boolean);
  const items = records.map((record, i) => ({record, i})).filter(({record}) =>
    query.every(part => folded(`${record.title} ${record.artist} ${record.format}`).includes(part)));
  $("catalog").replaceChildren(...(items.length ? items.map(({record, i}) => {
    const selected = record.id === current;
    const button = control("catalog-item" + (selected ? " current" : ""), "", () => {
      current = record.id; minimum = ""; render();
      $("catalog").querySelector('[aria-current="true"]')?.focus({preventScroll:true});
      if (matchMedia("(max-width: 730px)").matches)
        $("detail").scrollIntoView({block:"start"});
    });
    if (selected) button.setAttribute("aria-current", "true");
    const title = node("span");
    title.append(node("strong", "catalog-title", record.title), node("span", "catalog-artist", record.artist));
    const number = node("span", "catalog-num mono", ordinal(i + 1));
    number.setAttribute("aria-hidden", "true");
    button.append(img(record), title, number);
    return button;
  }) : [node("p", "blank", "Keine Platte gefunden.")]));
}

function priceBreakdown(record, cheapest) {
  const left = node("div", "total-cell");
  if (!cheapest) left.classList.add("empty-price");
  else if (cheapest.total > record.budget) left.classList.add("over");
  const caption = minimum ? "Bestpreis (gefiltert)" : "Bestpreis inkl. Versand";
  left.append(node("span", "price-label mono", caption), node("strong", "price", cheapest ? money(cheapest.total) : "—"));
  left.append(node("p", "delta", cheapest ? budgetDelta(record.budget - cheapest.total) : "Noch kein passendes Angebot"));
  const right = node("div", "budget-cell");
  right.append(node("span", "price-label mono", "Dein Budget"), node("strong", "price", money(record.budget)));
  const strip = node("div", "price-strip");
  strip.append(left, right);
  return strip;
}

function sortOffers(record) {
  return record.offers.filter(o => !minimum || grades.indexOf(o.grade) <= grades.indexOf(minimum))
    .sort((a, b) => a.total - b.total || grades.indexOf(a.grade) - grades.indexOf(b.grade) || a.seller.localeCompare(b.seller, "de-AT"));
}

function renderDetail(record) {
  const heading = node("div", "detail-heading"), info = node("div", "detail-info");
  info.append(node("p", "eyebrow mono", record.artist), node("h3", "detail-title", record.title));
  const albumDetails = [record.albumYear, record.format].filter(Boolean).join(" · ");
  if (albumDetails) info.append(node("p", "detail-meta", albumDetails));
  heading.append(img(record), info, control("square", "✎", () => openRecord(record), "Platte bearbeiten"));
  const offers = sortOffers(record);
  const offerHeader = node("div", "offer-head");
  offerHeader.append(node("h3", "", "Angebote"));
  const filters = node("div", "offer-filters");
  const label = node("label", "", "Mindestzustand");
  const selector = node("select");
  selector.id = "grade-filter";
  selector.add(new Option("Alle Zustände", ""));
  for (const grade of grades.slice(0, -1)) selector.add(new Option(grade + " oder besser", grade));
  selector.value = minimum;
  selector.addEventListener("change", () => {
    minimum = selector.value;
    renderDetail(record);
    $("grade-filter").focus({preventScroll:true});
  });
  label.append(selector);
  if (record.offers.length) filters.append(label);
  filters.append(control("action accent compact", "+ Angebot", () => openOffer(record), "Angebot hinzufügen"));
  offerHeader.append(filters);
  $("detail").replaceChildren(heading, priceBreakdown(record, offers[0]), offerHeader, offers.length ?
    offerTable(record, offers) : node("p", "blank", record.offers.length ? "Kein Angebot erfüllt diesen Mindestzustand." :
      "Noch keine Angebote. Trag deinen ersten Fund samt Versand ein."));
}

function offerTable(record, offers) {
  const table = node("table");
  table.append(node("caption", "sr", "Angebote nach Gesamtpreis aufsteigend"));
  const thead = node("thead"), row = node("tr");
  for (const name of ["Shop", "Zustand", "Platte", "Versand", "Gesamt", ""]) {
    const header = node("th", "", name);
    header.scope = "col";
    if (!name) header.append(node("span", "sr", "Bearbeiten"));
    row.append(header);
  }
  thead.append(row);
  const body = node("tbody");
  offers.forEach((offer, i) => {
    const tr = node("tr"), seller = node("td");
    let url;
    try { url = new URL(offer.url); } catch { }
    if (url && ["http:", "https:"].includes(url.protocol)) {
      const link = node("a", "offer-name", offer.seller + " ↗");
      link.href = url.href; link.target = "_blank"; link.rel = "noopener noreferrer";
      seller.append(link);
    } else seller.textContent = offer.seller;
    const grade = node("td");
    const badge = node("span", "grade", offer.grade === "?" ? "–" : offer.grade);
    if (offer.grade === "?") badge.setAttribute("aria-label", "Nicht angegeben");
    grade.append(badge);
    const total = node("td", "money");
    total.append(node("strong", "", money(offer.total)));
    if (i === 0) total.append(node("span", "tag", "Bestpreis"));
    const edit = node("td");
    edit.append(control("link-button", "✎", () => openOffer(record, offer), `Angebot von ${offer.seller} bearbeiten`));
    tr.append(seller, grade, node("td", "money", money(offer.price)), node("td", "money", money(offer.shipping)), total, edit);
    body.append(tr);
  });
  table.append(thead, body);
  const wrapper = node("div", "table-wrap");
  wrapper.tabIndex = 0;
  wrapper.setAttribute("role", "region");
  wrapper.setAttribute("aria-label", "Angebotstabelle, horizontal scrollbar");
  wrapper.append(table);
  return wrapper;
}

function openEditor({kind, record, offer, title, values}) {
  setup = {kind, record, offer};
  resetAlbumPicker();
  $("album-picker").hidden = !["record", "collection"].includes(kind) || !!record;
  $("modal-title").textContent = title;
  $("fields").replaceChildren($(`${kind}-fields`).content.cloneNode(true));
  for (const [field, value] of Object.entries(values))
    form.elements.namedItem(field).value = value ?? "";
  $("remove").hidden = kind === "collection" || (kind === "record" ? !record : !offer);
  notice($("error"), "");
  preview();
  dialog.showModal();
  form.querySelector("#fields input").focus();
}

function openRecord(record) {
  openEditor({kind:"record", title: record ? "Platte bearbeiten" : "Platte hinzufügen", record,
    values: record ? { title:record.title, artist:record.artist, format:record.format, art:record.art, budget:editMoney(record.budget) } : {}});
}

function openOffer(record, offer) {
  openEditor({kind:"offer", title: offer ? "Angebot bearbeiten" : "Angebot hinzufügen", record, offer,
    values: offer ? { seller:offer.seller, grade:offer.grade, price:editMoney(offer.price), shipping:editMoney(offer.shipping), url:offer.url } : {}});
}

async function perform(action, message, inDialog = true) {
  if (busy) return;
  busy = true;
  $("save").disabled = $("remove").disabled = $("load-demo").disabled = true;
  notice(inDialog ? $("error") : $("status"), "");
  try {
    const selected = await action();
    if (inDialog) dialog.close();
    try {
      await load(selected);
      notice($("status"), message);
    } catch { notice($("status"), message + " Ansicht konnte nicht aktualisiert werden. Bitte neu laden."); }
  } catch (error) {
    notice(inDialog ? $("error") : $("status"), error.message);
  } finally {
    busy = false;
    $("save").disabled = $("remove").disabled = $("load-demo").disabled = false;
  }
}

$("new-record").addEventListener("click", () => openRecord());
$("collection-add").addEventListener("click", () => openEditor({
  kind: "collection", title: "Zur Sammlung hinzufügen", values: {}
}));
$("search").addEventListener("input", renderCatalog);
$("modal-close").addEventListener("click", () => { if (!busy) dialog.close(); });
dialog.addEventListener("cancel", event => { if (busy) event.preventDefault(); });
form.addEventListener("input", preview);
$("load-demo").addEventListener("click", () => perform(() => api("demo", "POST"), "Fiktive Beispieldaten geladen.", false));
form.addEventListener("submit", event => {
  event.preventDefault();
  const {kind, record, offer} = setup;
  if (kind === "collection") { addToCollection(); return; }
  perform(async () => {
    const payload = Object.fromEntries(new FormData(form));
    if (kind === "record") {
      if (!record && pickedAlbum) payload.albumPick = pickedAlbum.token;
      payload.budget = cents(payload.budget, "Budget");
      if (!payload.budget) throw new Error("Budget: Bitte mindestens 0,01 € eingeben.");
      const row = await api(record ? `records/${record.id}` : "records", record ? "PUT" : "POST", payload);
      if (!record) { $("search").value = ""; minimum = ""; }
      return row?.id ?? record?.id;
    }
    payload.price = cents(payload.price, "Plattenpreis");
    payload.shipping = cents(payload.shipping, "Versand");
    const target = `records/${record.id}/offers` + (offer ? `/${offer.id}` : "");
    await api(target, offer ? "PUT" : "POST", payload);
    minimum = "";
    return record.id;
  }, kind === "record" ? "Platte gespeichert." : "Angebot gespeichert.");
});
$("remove").addEventListener("click", () => {
  const {kind, record, offer} = setup;
  if (!confirm(kind === "record" ?
    `„${record.title}“ samt allen Angeboten entfernen?` : `Angebot von „${offer.seller}“ entfernen?`)) return;
  perform(async () => {
    await api(`records/${record.id}` + (offer ? `/offers/${offer.id}` : ""), "DELETE");
    if (kind === "record") minimum = "";
    return record.id;
  }, kind === "record" ? "Platte entfernt." : "Angebot entfernt.");
});

let pickedAlbum = null, pickerTimer, pickerRequest, pickerQuery = "";

function resetAlbumPicker() {
  pickerRequest?.abort();
  pickerRequest = null;
  pickerQuery = "";
  clearTimeout(pickerTimer);
  pickedAlbum = null;
  $("album-picker").open = false;
  $("album-search").value = "";
  $("album-results").replaceChildren();
  $("album-results").hidden = true;
  notice($("album-search-status"), "");
  notice($("selected-album"), "");
}

function pickerStatus(text) { notice($("album-search-status"), text); }

async function searchAlbums() {
  clearTimeout(pickerTimer);
  const title = $("album-search").value.trim();
  if (title.length < 3) { pickerStatus("Gib mindestens drei Zeichen ein."); return; }
  if (pickerRequest && !pickerRequest.signal.aborted && pickerQuery === title) return;
  pickerRequest?.abort();
  const controller = new AbortController();
  pickerRequest = controller;
  pickerQuery = title;
  $("album-results").replaceChildren();
  $("album-results").hidden = true;
  pickerStatus("Alben werden gesucht …");
  try {
    const response = await fetch("/api/wishlist-albums/search", {
      method: "POST", signal: controller.signal,
      headers: {"X-Crate-Index":"1","Content-Type":"application/json"},
      body: JSON.stringify({title})
    });
    const data = await response.json();
    if (controller.signal.aborted || pickerRequest !== controller) return;
    if (!response.ok) throw new Error(data?.message ?? "Die Albumsuche ist gerade nicht erreichbar.");
    if (!data.length) { pickerStatus("Keine passenden Alben. Du kannst unten manuell eintragen."); return; }
    pickerStatus(`${data.length} ${data.length === 1 ? "Album" : "Alben"} gefunden. Wähle einen Treffer.`);
    $("album-results").replaceChildren(...data.map(albumResult));
    $("album-results").hidden = false;
  } catch (error) {
    if (!controller.signal.aborted && pickerRequest === controller)
      pickerStatus(error.message || "Die Albumsuche ist gerade nicht erreichbar.");
  } finally { if (pickerRequest === controller) pickerRequest = null; }
}

function albumResult(album) {
  const item = node("li"), button = control("album-result", "", () => selectAlbum(album));
  const art = node("span", "album-result-art", [...album.artist].filter(c => /\p{L}|\p{N}/u.test(c)).slice(0, 2).join("").toUpperCase());
  art.setAttribute("aria-hidden", "true");
  if (album.preview) {
    const image = node("img");
    image.src = `/api/wishlist-albums/${encodeURIComponent(album.token)}/cover`;
    image.alt = "";
    image.loading = "lazy";
    image.addEventListener("error", () => image.remove(), {once:true});
    art.append(image);
  }
  const names = node("span", "album-result-names");
  names.append(node("strong", "", album.title), node("span", "", [album.artist, album.year].filter(Boolean).join(" · ")));
  button.append(art, names, node("span", "album-result-select", "Auswählen"));
  item.append(button);
  return item;
}

function selectAlbum(album) {
  pickedAlbum = album;
  form.elements.namedItem("title").value = album.title;
  form.elements.namedItem("artist").value = album.artist;
  $("album-picker").open = false;
  notice($("selected-album"), [album.artist, album.title, album.year].filter(Boolean).join(" · "));
  (form.elements.namedItem("budget") ?? form.elements.namedItem("purchaseMonth")).focus();
}

$("album-search").addEventListener("input", () => {
  pickerRequest?.abort();
  clearTimeout(pickerTimer);
  $("album-results").replaceChildren();
  $("album-results").hidden = true;
  pickerStatus("");
  if ($("album-search").value.trim().length >= 3)
    pickerTimer = setTimeout(searchAlbums, 625);
});
$("submit-album-search").addEventListener("click", searchAlbums);
$("album-search").addEventListener("keydown", event => {
  if (event.key === "Enter") { event.preventDefault(); searchAlbums(); }
});
$("album-picker").addEventListener("toggle", () => {
  if (!$("album-picker").open) {
    clearTimeout(pickerTimer);
    pickerRequest?.abort();
  }
});
form.addEventListener("input", event => {
  if (pickedAlbum && ["title", "artist"].includes(event.target.name)) {
    pickedAlbum = null;
    notice($("selected-album"), "Online-Auswahl verworfen. Die Platte wird manuell gespeichert.");
  }
});
dialog.addEventListener("close", resetAlbumPicker);

async function addToCollection() {
  if (busy) return;
  busy = true;
  $("save").disabled = true;
  notice($("error"), "");
  try {
    const data = Object.fromEntries(new FormData(form));
    if (pickedAlbum) data.albumPick = pickedAlbum.token;
    const row = await api("collection/manual", "POST", data);
    dialog.close();
    document.dispatchEvent(new CustomEvent("crate-collection-added", {detail: row}));
  } catch (error) {
    notice($("error"), error.message);
  } finally {
    busy = false;
    $("save").disabled = false;
  }
}

function refreshWishlistCoverControls() {
  $("wishlist-cover-tools").hidden = !ready || !records.length;
  $("wishlist-demo-note").hidden = !records.some(row => row.isDemo);
  $("find-wishlist-covers").disabled = !!wishlistSearch || !records.some(row => !row.isDemo && !row.hasAlbumCover);
  $("stop-wishlist-covers").hidden = !wishlistSearch;
}

async function findWishlistCovers() {
  const missing = records.filter(row => !row.isDemo && !row.hasAlbumCover);
  if (!missing.length || wishlistSearch) return;
  const controller = new AbortController();
  wishlistSearch = controller;
  refreshWishlistCoverControls();
  $("wishlist-cover-progress").hidden = false;
  const progress = $("wishlist-cover-meter");
  const statusArea = $("wishlist-cover-status");
  progress.max = missing.length;
  progress.value = 0;
  let found = 0, skipped = 0, failed = 0, checked = 0, consecutiveErrors = 0;
  const summary = () => `${checked} / ${missing.length} geprüft · ${found} gefunden · ${skipped} ohne eindeutiges Cover` +
    (failed ? ` · ${failed} vorübergehend nicht verfügbar` : "");
  statusArea.textContent = summary();
  try {
    for (const row of missing) {
      if (controller.signal.aborted) break;
      try {
        const {status} = await api(`records/${row.id}/cover/resolve`, "POST", undefined, controller.signal);
        if (status === "found") { found++; consecutiveErrors = 0; }
        else if (status === "cached" || status === "demo") { consecutiveErrors = 0; }
        else if (["unmatched", "ambiguous", "unavailable"].includes(status)) { skipped++; consecutiveErrors = 0; }
        else { failed++; consecutiveErrors++; }
      } catch {
        if (controller.signal.aborted) break;
        failed++;
        consecutiveErrors++;
      }
      progress.value = ++checked;
      statusArea.textContent = summary();
      if (consecutiveErrors >= 3) break;
    }
  } finally {
    let finish = controller.signal.aborted ? " · Suche gestoppt." :
      checked < missing.length ? " · Suche wegen vorübergehender Fehler pausiert." : " · Fertig.";
    wishlistCoverRevision++;
    try { await load(); } catch { finish += " Ansicht konnte nicht aktualisiert werden."; }
    wishlistSearch = null;
    refreshWishlistCoverControls();
    statusArea.textContent = summary() + finish;
  }
}

$("find-wishlist-covers").addEventListener("click", findWishlistCovers);
$("stop-wishlist-covers").addEventListener("click", () => wishlistSearch?.abort());

load().catch(error => notice($("status"), "Wunschregal nicht verfügbar: " + error.message));
