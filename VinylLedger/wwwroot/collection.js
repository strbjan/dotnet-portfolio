const $ = id => document.getElementById(id);
let library = [], loaded = false, busy = false;
const monthLabel = new Intl.DateTimeFormat("de-AT", {year:"numeric", month:"long", timeZone:"UTC"});

function element(tag, classes, content) {
  const node = document.createElement(tag);
  node.className = classes;
  node.textContent = content;
  return node;
}

async function request(path = "", method = "GET", data = null) {
  const headers = {"X-Crate-Index":"1"};
  if (data) headers["Content-Type"] = "application/json";
  const response = await fetch("/api/collection" + path, { method, headers, body:data ? JSON.stringify(data) : null });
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
  const query = $("collection-search").value.toLocaleLowerCase("de-AT").trim().split(/\s+/).filter(Boolean);
  const groups = new Map();
  for (const row of library) {
    const haystack = [row.artist, row.title, row.label, row.catalog, row.format, row.folder, row.purchaseMonth]
      .join(" ").toLocaleLowerCase("de-AT");
    if (!query.every(word => haystack.includes(word))) continue;
    if (!groups.has(row.purchaseMonth)) groups.set(row.purchaseMonth, []);
    groups.get(row.purchaseMonth).push(row);
  }
  $("collection-groups").replaceChildren(...Array.from(groups, ([month, rows]) => {
    const section = element("section", "month-group", "");
    const header = element("header", "month-head", "");
    const name = month ? monthLabel.format(new Date(month + "-01T00:00:00Z")) : "Kaufmonat unbekannt";
    header.append(element("h3", "", name), element("span", "mono", String(rows.length)));
    section.append(header, ...rows.map(row => {
      const record = element("article", "library-record", "");
      const title = element("div", "", "");
      title.append(element("strong", "", row.title), element("p", "", row.artist));
      const parts = [row.label, row.catalog, row.released === "0" ? "" : row.released, row.format].filter(Boolean);
      record.append(title, element("p", "", parts.join(" · ")));
      return record;
    }));
    return section;
  }));
  if (!groups.size) $("collection-groups").append(element("p", "blank collection-blank", library.length ?
    "Keine Platte gefunden." : "Noch keine Platten importiert."));
}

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
  $("collection-import").disabled = $("clear-collection").disabled = true;
  status("");
  try {
    await action();
  } catch (error) { status(error.message, true); }
  finally {
    busy = false;
    $("collection-import").disabled = $("clear-collection").disabled = false;
  }
}

$("show-wishlist").addEventListener("click", () => select(false));
$("show-collection").addEventListener("click", () => select(true));
$("collection-search").addEventListener("input", render);
$("collection-form").addEventListener("submit", event => {
  event.preventDefault();
  mutate(async () => {
    const file = $("collection-file").files[0];
    if (!file) throw new Error("Wähle zuerst eine CSV-Datei aus.");
    if (file.size > 1_048_576) throw new Error("Die CSV-Datei darf maximal 1 MiB groß sein.");
    const result = await request("/import", "POST", {csv: await file.text()});
    const message = `Import: ${result.added} neu, ${result.updated} aktualisiert, ${result.unchanged} unverändert.` +
      (result.duplicates ? ` Mehrfache Pressungen in dieser CSV: ${result.duplicates}.` : "");
    $("collection-form").reset();
    try { await load(); status(message); }
    catch { status(message + " Ansicht konnte nicht aktualisiert werden. Bitte neu laden.", true); }
  });
});
$("clear-collection").addEventListener("click", () => {
  if (!confirm("Alle importierten Platten aus der lokalen Sammlung entfernen? Dein Wunschregal bleibt erhalten.")) return;
  mutate(async () => {
    await request("", "DELETE");
    await load();
    status("Sammlung geleert. Dein Wunschregal ist unverändert.");
  });
});
