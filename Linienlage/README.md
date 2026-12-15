# Linienlage Wien

Eine Öffi-Leitstelle als **Blazor WebAssembly / ASP.NET Core / EF Core** Projekt.
Sie verbindet die offiziellen GTFS-Fahrplandaten mit aktuellen Abfahrten und
Störungsmeldungen der Wiener Linien.

## Download: Vollversion mit Live-Daten

| System | Download |
| --- | --- |
| macOS 14+ · Apple Silicon | [DMG](https://github.com/strbjan/dotnet-portfolio/releases/download/linienlage-desktop-v1.1.0/Linienlage-Wien-macOS-AppleSilicon.dmg) |
| macOS 14+ · Intel | [DMG](https://github.com/strbjan/dotnet-portfolio/releases/download/linienlage-desktop-v1.1.0/Linienlage-Wien-macOS-Intel.dmg) |
| Windows 10/11 · x64 | [ZIP](https://github.com/strbjan/dotnet-portfolio/releases/download/linienlage-desktop-v1.1.0/Linienlage-Wien-Windows-x64.zip) |

**Mac:** DMG öffnen und Linienlage Wien in Programme ziehen. Die App ist
ad-hoc signiert, nicht notarisiert. **Windows:** ZIP vollständig entpacken
und `LinienlageWien.exe` öffnen. Die Windows-Ausgabe ist unsigniert. Das
Betriebssystem kann beim ersten Start deshalb warnen. Prüfsummen stehen im
[Release](https://github.com/strbjan/dotnet-portfolio/releases/tag/linienlage-desktop-v1.1.0).
Bei firmeneigenen Geräten bitte die Sicherheitsvorgaben beachten.

Kein Browserfenster, kein Konto, keine separate .NET-Installation. Die App
fragt Live-Daten beim Start und danach jede Minute ab, solange der Live-Modus
offen ist. Ohne Internet bleibt die Karte nutzbar und die letzte verfügbare
Abfrage wird als alt markiert, sofern sie noch nicht abgelaufen ist.
Gespeicherte Wege bleiben lokal in der App.

**[Öffentliche Web-Version](https://linienlage.jnstbr.com/)**:
Öffnet standardmäßig mit echten Abfahrten und Meldungen. „Demo öffnen“ schaltet ausdrücklich auf Beispieldaten. Kein Login und keine Installation erforderlich. Die Karte lässt sich mit Maus, Touch oder Pfeiltasten verschieben und zoomen; „Übersicht“ setzt die Ansicht zurück.

Im öffentlichen Web unter **Route** zwei Adressen oder Haltestellen in Wien eingeben und bei mehreren Treffern den passenden Vorschlag auswählen. Der Planer zeigt Öffi- und Fußwegabschnitte; Straßen und Abbiegehinweise erscheinen nur dort, wo die Datenquelle sie liefert. Abfahrtszeiten können Planzeiten sein. Das ist keine österreichweite oder Auto-Routenplanung. Details zu Datenquellen und Adressverarbeitung: [Hosted Gateway](HostedGateway/).

## Run

```bash
cd Linienlage
bash scripts/run.sh
```

[http://127.0.0.1:5201](http://127.0.0.1:5201) öffnen. Benötigt .NET 10 SDK.
Zum Vorführen **Demo öffnen**, **U3: Betriebsstörung** wählen und die ausdrücklich
gemeldete Station auf der Karte sowie ihre Beispielabfahrten ansehen. Unter
**Meine Wege** eine Pendelstrecke speichern und nach einem Reload erneut prüfen.
Im Live-Modus eine Station für echte Abfahrten auswählen.

## Aufbau

- **Client:** .NET 10 Blazor WASM, SVG-Netzkarte, Standortwahl, Linienfilter
  und Meldungsdetails, lokale Wege ohne Konto. Bei nicht vorhandenem Live-Endpunkt
  bleibt der klar gekennzeichnete Vorführmodus aktiv.
- **Desktop:** Electron zeigt dieselbe Blazor-App im eigenen Fenster und
  startet das eingebettete, eigenständige ASP.NET-Backend. Gespeicherte Wege liegen im lokalen App-Profil, auch wenn der interne Port
  bei jedem Start neu gewählt wird. Die UI hat keinen Node-Zugriff; der Loopback-Port verlangt
  ein zufälliges Sitzungstoken. Der Backend-Prozess wird beim Beenden gestoppt.
- **Core:** C#-Normalisierung der offiziellen Feed-Antworten, strikte Erkennung
  von Feed-Fehlern und konservativer Vergleich der Meldungen mit gespeicherten
  Wegen. Eine allgemeine Linienmeldung ist keine bestätigte Sperre jeder Station.
- **Server:** ASP.NET Core und EF Core mit SQLite; die letzten erfolgreichen
  Abfragen bleiben pro Abrufschlüssel erhalten. Laufende Requests werden
  begrenzt, identische Abfragen für mindestens 35 Sekunden wiederverwendet.
  Alte Daten werden ausdrücklich als solche markiert; bei fehlendem brauchbaren
  Stand sagt die App „nicht verfügbar“, nie „keine Störung“.
- **Import:** Das reproduzierbare [Skript](scripts/import_gtfs.py) liest die
  offizielle GTFS-ZIP, filtert auf einen Betriebstag und erzeugt eine kompakte
  Karte aus repräsentativen Linienverläufen mit 168 Stationen und 8 Linien.
  Die GTFS-Übersicht ist eine Auswahl, keine eigene Routing-Engine oder vollständige Netzansicht. Die Web-Routen kommen aus der Wiener-Linien-Auskunft.
  Abfahrtsdaten pro Station können weitere Linien am Knoten enthalten.

## Quellen

- [Wiener Linien Echtzeitdaten, Stadt Wien](https://www.data.gv.at/katalog/dataset/cfba4373-a654-3e0b-80f8-348738169f95)
- [GTFS Wien, Stadt Wien](https://www.data.gv.at/datasets/ab4a73b6-1c2d-42e1-b4d9-049e04889cf0?locale=de)
- [Original-GTFS-Archiv](https://www.wienerlinien.at/ogd_realtime/doku/ogd/gtfs/gtfs.zip)
- Datenquelle und Netzwerk-Snapshot sind CC BY 4.0, siehe Katalog. Keine
  offizielle App und kein verlässlicher Ersatz für aktuelle Reiseauskunft.

## Tests

`dotnet test Tests/Linienlage.Tests.csproj -c Release` prüft Zeitzonen,
Echtzeit vs. Planzeit, fehlerhafte Feed-Antworten, Meldungszuordnung und
den SQLite-Fallback samt Neustart und parallelen Abrufen. Die Tests
nutzen fiktive Feed-Fixtures und kontaktieren keine echten Verkehrsdaten.


### Desktop selbst bauen

Auf macOS oder Windows mit .NET 10 SDK und Node 24:

```bash
cd Linienlage/Desktop
npm ci --ignore-scripts
node package.cjs
```

Der [Paket-Workflow](https://github.com/strbjan/dotnet-portfolio/actions/workflows/linienlage-desktop.yml)
mountet bzw. entpackt jedes fertige Paket und prüft das echte Startfenster,
das interne Sitzungstoken, den Blazor-Start und den Wechsel in den Demo-Modus.

### Gewässerdarstellung

Die Wasser-Ebene verwendet offene Daten der Stadt Wien (CC BY 4.0):
[Gewässernetz](https://www.data.gv.at/datasets/ac4c2ac5-6be4-4471-bbf4-f09228f5db04?locale=de),
[stehende Gewässer](https://www.data.gv.at/katalog/datasets/ac478f32-3e3b-4c04-bc7d-aa75069b6367)
und [Gewässerflächen der Flächenmehrzweckkarte](https://www.data.gv.at/katalog/datasets/80dd5f90-8ed9-49b8-9b6e-d3c40eb46023).
Das [Importskript](scripts/import_water.py) vereinfacht die Geometrie, lässt
aber den Maßstab, die geographische Projektion und die separate Linien-Ebene unverändert.

Das [Straßennetz der Stadt Wien](https://www.data.gv.at/datasets/1039ed7e-97fb-435f-b6cc-f6a105ba5e09?locale=de) ist eine vereinfachte, unbeschriftete Auswahl aus dem GIP-Straßengraphen (CC BY 4.0). Über **Straßen** blendet man sie ein oder aus.
