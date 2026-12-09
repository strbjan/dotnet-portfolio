# Linienlage Wien

Eine Öffi-Leitstelle als **Blazor WebAssembly / ASP.NET Core / EF Core** Projekt.
Sie verbindet die offiziellen GTFS-Fahrplandaten mit aktuellen Abfahrten und
Störungsmeldungen der Wiener Linien.

**[Öffentliche Browser-Demo](https://linienlage-wien.aloftlotus16.chatgpt.site)**:
Die auffälligen Fälle und Abfahrtsbeispiele sind simuliert, die Netzkarte
stammt aus dem offiziellen Fahrplan. Der lokale ASP.NET-Server aktiviert die
echten Live-Daten. Die Web-Demo benötigt kein Login und keine Installation.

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
  Die Karte ist eine Auswahl, keine Routing-Engine oder vollständige Netzansicht.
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
