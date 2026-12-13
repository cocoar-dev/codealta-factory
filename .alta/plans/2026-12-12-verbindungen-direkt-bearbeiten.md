---
title: Verbindungen direkt bearbeiten und Bausteingrößen berücksichtigen
status: blocked
created: 2026-12-12
summary: Linien und Knicke ohne Alt ziehen, Anschlüsse mitführen und manuelle Verläufe erhalten. Die Geometrie auf variable Kartengrößen vorbereiten. Größenänderung und Beschreibung separat entscheiden.
---

# Verbindungen direkt bearbeiten

## Ziel und Umfang

Eine Linie lässt sich dort greifen, wo sie verläuft. Der Benutzer zieht sie aus dem Weg, verschiebt danach einen Baustein und findet beim nächsten Öffnen seinen Verlauf wieder. Weder ein Layoutwechsel noch ein Menü oder eine Modifikatortaste ist dafür nötig. React Flow, rechtwinklige Linien mit abgerundeten Ecken, die drei Anordnungen und der bestehende Workflow-Editor bleiben erhalten. Keine neuen externen Abhängigkeiten, keine zusätzlichen Build-Schritte und keine Änderungen am CodeAlta-Host. Kein ELK, kein Import von BPMN-Code.

**Erste Lieferung:** Schritte 1–7. Die Alt-/Option-Geste entfällt vollständig. Bestehende Seitenangaben bleiben gültig. Variable Größen werden bereits unterstützt und getestet, aber es gibt noch keine Größenanfasser oder neue Beschreibung im Datenmodell. Die beiden Folgepakete am Ende stehen nicht zur automatischen Ausführung an.

**Referenz für das Bediengefühl:** `diagram-js` – `Bendpoints.js`, `ConnectionSegmentMove.js`, `BendpointSnapping.js`; `bpmn-js` – `BpmnLayouter.js`. Übernehmen: Trefferzonen, achsengebundenes Ziehen, mitwandernde Anschlüsse und Reparatur vor Neuberechnung. Nicht übernehmen: BPMN-spezifische Regeln. Factory-Ports bleiben fachlich eindeutig.

## Bedienvertrag

| Aktion | Ergebnis |
| --- | --- |
| Maus über eine Linie | Nur dort einen dezenten Griff und passenden Cursor zeigen. Portname bleibt lesbar, andere Elemente behalten ihre Deckkraft. Kein Auswahlklick nötig. |
| Gerade Strecke ziehen | Horizontale Strecke bewegt sich vertikal, vertikale horizontal. Nachbarstücke wachsen oder schrumpfen, entferntere Knicke bleiben stehen. |
| Erstes, letztes oder einziges Segment ziehen | Der Anschluss gleitet auf der Kante mit. Über die Kartenecke hinaus entsteht bei Bedarf ein neuer Knick; beim Zurückziehen verschwindet er wieder. Bei der einzigen Strecke beide Enden berücksichtigen. |
| Bestehenden Knick ziehen | Knick folgt der Maus, beide Nachbarn werden rechtwinklig angeschlossen. Beim Geradeziehen überflüssige Punkte entfernen. |
| Nahe einem Segmentende außerhalb des Anschlusses ziehen | Einen neuen Knick mit orthogonalen Nachbarstücken erzeugen. Kein neuer Punkt durch bloßes Klicken. |
| Anschluss selbst ziehen | Wie bisher verbinden bzw. umhängen. Das angrenzende Liniensegment positioniert den Anschluss am selben Block. Keine konkurrierenden Drag-Aktionen auf dem Port. |
| Kontextmenü | Seitenwahl erhalten. Zusätzlich „Verlauf zurücksetzen“ für diese Linie; gemeinsame Ausgänge ausdrücklich als gemeinsam kennzeichnen und separat zurücksetzen. Bei ausgewählter Linie dieselbe Aktion per Tastatur erreichbar machen. |
| Escape, Abbruch, Verlust der Maussteuerung | Exakt zum Zustand vor dem Ziehen zurückkehren, einschließlich vorherigem Änderungsstatus. |
| Loslassen | Genau eine Änderung am Entwurf, falls sich wirklich etwas geändert hat. Erst „Speichern“ schreibt die Datei. „Verwerfen“ stellt den gespeicherten Zustand wieder her. |

## 1. Ausgangsverhalten und Testfälle festhalten

- [x] Den aktuellen Stand der uncommitteten Editorarbeit beibehalten, nicht vom letzten Commit neu aufbauen. In `plugin/factory/ui/graph.js` die Rollen von `arrange`, `layoutOf`, `routesOf`, `pointsOf`, `pathOf`, `tagOf`, `setSide` und `detour` prüfen. In `board.js` und `canvas.js` Klick, Drag, Hover, Reconnect, Messung und Speichern verfolgen.
- [x] Geometrie-Fälle in `plugin/factory/tests/graph.mjs` anlegen: gerade Verbindung, versetztes `unmark → end`, U-Rückweg, S-Kurve, Hindernis, zwei Ausgänge zum selben Ziel, mehrere Ziele am selben Port, schmale Start-/Endkarten. `issue-to-merge` als komplexen Vergleich und `quality-gates` für Verzweigungen verwenden. Keine Abhängigkeit von einem fremden Projekt.
- [x] Vorab prüfen, ob der installierte React-Flow-Host den Zugriff auf das bestehende SVG-Interaktionssegment und die Umrechnung von Bildschirm- in Diagrammkoordinaten wie benötigt erlaubt. Kleinster Nachweis: ein Segment bei zwei Zoomstufen bewegen, ohne Pan, Reconnect oder Block-Drag auszulösen. Kein neuer dauerhaft sichtbarer Prototyp.

## 2. Eine gemeinsame Geometrie für Karten und Linien

- [x] Aus Position und tatsächlich gemessener Breite/Höhe ein Rechteck je Karte bilden. Dieselben Rechtecke für Routing, Anschlusspositionen, Vorschau, Trefferzonen und Hindernisse verwenden. `BLOCK` nur als Fallback vor der ersten Messung. Größen nach Workflow, Ebene und Block trennen, damit gleichnamige Blöcke in Subflows keine Maße erben.
- [x] `arrange` um optionale Maße erweitern. Kompakt: Spaltenbreiten und Zeilenhöhen aus den jeweils größten Karten plus Mindestabstand für Spuren bestimmen, Umkehrspalten ausrichten. Horizontal/vertikal: analog entlang der Hauptachse und bei parallelen Zweigen. Die bisherigen Abstände für Standardkarten beibehalten. Bestehende gespeicherte Positionen nicht beim Messen oder Öffnen überschreiben.
- [x] Die sichtbare Linie aus **einer** Folge rechtwinkliger Punkte ableiten. `pathOf` rundet nur für die Anzeige; `tagOf`, Hit-Tests und Bearbeitung verwenden dieselben ungerundeten Punkte mit tatsächlichen Handle-Offsets. Doppelte und kollineare Zwischenpunkte entfernen; keine diagonalen Stücke oder Nullsegmente. Bei Bedarf reine Geometriefunktionen aus `graph.js` in ein benachbartes UI-Modul ziehen, ohne React-Abhängigkeiten.
- [x] Prüfen: verschieden große Karten in allen drei Modi, geänderte Höhe nach Textumbruch, zusätzliche Statuszeile im Lauf, unterschiedlich große Start-/Endkarten. Keine Positionsänderung und kein Dirty-Flag durch bloße Messung.

## 3. Darstellung speichern, ohne die Ausführung zu verändern

- [x] `from`, `port`, `to` und `edgeKey` bleiben die Identität. Vorhandene `fromSide`/`toSide` bleiben kompatibel. Als optionale Darstellungsdaten pro Verbindung `fromOffset`/`toOffset` als Anteil der jeweiligen Kantenlänge (0–1) und `waypoints` als Liste innerer `[x, y]` in Diagrammkoordinaten vorsehen. Oben/unten von links messen, links/rechts von oben. Randabstand zur Ecke beim Anzeigen begrenzen. Keine Bildschirmkoordinaten, abgerundeten SVG-Pfade, gemessenen Kartenmaße oder abgeleiteten Endpunkte speichern.
- [x] Beispiel: `{"from":"review","port":"rework","to":"implement","fromSide":"left","fromOffset":0.4,"waypoints":[[260,310],[260,74]],"toSide":"bottom"}`. Ein Seitenwert ohne Offset bedeutet weiterhin automatische Verteilung auf dieser Seite. Ohne manuelle Angaben bleibt das bisherige automatische Routing aktiv. Bei einer manuell verschobenen geraden Linie reichen die Anschlüsse; leere Felder weglassen. Vor dem Speichern auf stabile Genauigkeit normalisieren, um wiederholte Rundungsänderungen zu vermeiden.
- [x] In `service/Factory.Service/Definitions.cs` optionale Felder ergänzen. Unvollständige, nicht endliche oder geometrisch unbrauchbare Eingaben kontrolliert behandeln: klare Fehler für strukturell ungültige Daten, automatische Ersatzroute bei nicht darstellbarer Geometrie. Bestehende Dateien ohne neue Felder nicht migrieren. Vor Update des Dienstes nicht bloß das Plugin installieren, da sonst neue Felder beim Speichern verloren gehen können.
- [x] In `Facts.cs` alle neuen Darstellungsfelder auch in verschachtelten Definitionen vom Verhaltensfingerabdruck ausnehmen. In `Subflows.cs` die logische Deduplizierung nach Quelle, Port und Ziel erhalten. `FactoryCore.WorkflowChanged` getrennt prüfen: reine Leitungsänderungen sollen nicht als Ausführungsänderung gelten; bestehende Semantik anderer Felder nicht beiläufig ändern. Lauf-Snapshots lesen nur ihre eigene Geometrie, nie den neueren Entwurf.
- [x] Gemeinsame Ausgänge: Seite und Offset je `(from, port)` synchron halten, wie heute bei `setSide`; Eingänge und Innenpunkte pro Verbindung. Einen neuen Zweig mit derselben Ausgangsposition starten. Beim Verschieben eines gemeinsamen ersten Segments die übrigen Zweige nur am Anschluss nachführen. „Verlauf zurücksetzen“ entfernt keine Fixierung, die andere Zweige benötigen.
- [x] Tests: JSON-Roundtrip mit neuen und alten Feldern, Speichern ohne graphische Änderung, gleichbleibender Fingerabdruck, unveränderte Zielmenge bei Fan-out und Subflows. Betroffene Tests: `WorkflowFileTests`, `EvidenceTests`, `WorkflowChangeTests`, `SubflowTests`.

## 4. Segmentverschiebung und stabile Reparatur

- [x] Reine Operationen für Segment, Knick, Einfügen, Vereinfachen und Reparieren implementieren. Eingabe: unveränderter Ausgangspfad, Rechtecke, betroffener Index und Delta seit Drag-Beginn. Nicht jedes Mausereignis auf das vorherige Ergebnis aufaddieren. Der aktive Griff bleibt beim Entstehen oder Wegfallen von Knicken logisch derselbe.
- [x] Bei Innenstücken nur die gemeinsame Achse der beiden Endpunkte ändern. An den Karten die Schnittpunkte mit der Außenkante bestimmen. Bei fehlendem Platz eine kurze rechtwinklige Umleitung einfügen. Explizite Seiten aus dem Kontextmenü respektieren; eine manuelle Linienbewegung darf den Offset verschieben. Nicht durch eine Karte zurücklaufen. Mindestabstände zu Ecken, Pfeilspitzen und anderen Ports beachten.
- [x] Einrasten zunächst an Ausgangslage, Nachbarknicken, gegenüberliegendem Anschluss und Kartenmitte. Startwerte: 8 Bildschirm-Pixel zum Einrasten, 12 zum Lösen; bei Zoom in Diagrammeinheiten umrechnen. Nur während des Einrastens eine feine Hilfslinie zeigen. An engen Stellen immer die gültige vor der nächstgelegenen Position bevorzugen.
- [x] Bestehenden Verlauf vor Neuberechnung reparieren: bei einem bewegten oder vergrößerten Block zuerst nur das betroffene Ende bis zum ersten stabilen Knick ändern. Bei identischer Gruppenverschiebung alle Innenpunkte mitverschieben. Bei einem neu dazwischenliegenden Hindernis nur den kollidierenden Teil neu führen. Unbeteiligte Linien bleiben unverändert. Automatische Linien beim kleinen Verschieben nicht voreilig auf andere Seiten wechseln lassen; letzte gültige Geometrie während der Geste halten.
- [x] Prioritäten: korrekter fachlicher Port, gültiger Kartenaustritt, keine Kartendurchquerung, dann manuelle Führung und möglichst wenige neue Knicke. Automatische Spuren um manuelle Linien herum planen, nicht umgekehrt. Bei unmöglicher Lage durch überlappende Karten die letzte gültige Vorschau behalten und ungültiges Ablegen nicht speichern. Bei temporären Größenänderungen im Lauf nur die Anzeige reparieren.
- [x] Tests mit gerader Einzelstrecke, allen vier Seiten, Hin- und Zurückziehen über die Ecke, engem Zwischenraum, verschobenen Hindernissen, fünf Pixel Blockbewegung und mehrfacher Normalisierung. Kein unbeschränktes Suchen bei großen Graphen; die normale Vorschau bleibt lokal.

## 5. Direktmanipulation in React Flow und Entfernung von Alt

- [x] In `board.js::Line` die vorhandene Linien-Trefferfläche verwenden. In Bildschirmnähe einer Ecke hat der Knick Vorrang; im mittleren Bereich (Richtwert zwei Drittel) das Segment, daneben das Einfügen. Reservierte Port- und Reconnect-Zonen haben Vorrang. Kurze Segmente ohne Platz für mehrere Zonen nur eindeutig bedienbar machen. Keine überlagernden unsichtbaren Elemente, die andere Linien blockieren.
- [x] `canvas.js` verwaltet eine aktive Geste je Board mit Verbindungs-ID, Pointer-ID, Ausgangsgeometrie und Vorschau. Pointer Capture an einem stabilen Element, Bewegungsschwelle etwa 3 Bildschirm-Pixel. Während des Ziehens Pan, Auswahlrahmen und Reconnect nur für die aktive Geste unterbinden. Auf Pointer-Up einmal `edit` aufrufen; bei Escape, `pointercancel`, unerwartetem Capture-Verlust, Ansichtswechsel oder Unmount sauber abbrechen. Zoom und Pan korrekt umrechnen.
- [x] In `board.js::Block` den Alt-Drag samt Pointer-Handlern entfernen. `data.place`, `data-attach`, Alt-Hinweise in Legende, Tooltip, Seitenmenü, Übersetzungen und Tests entfernen. Den bisherigen Schutz für normale Tastaturkürzel mit Alt nicht pauschal löschen. `setSide` und Rechtsklick als Alternative behalten, keine versteckte Ersatzgeste.
- [x] Sichtbare Hilfe: „Linie ziehen: Verlauf ändern · Rechtsklick: zurücksetzen“. Cursor und ein kleiner Griff folgen dem erreichbaren Segment, Knicke werden bei Nähe sichtbar. Keine Opacity-Änderung anderer Elemente, kein Flackern durch wechselnde Z-Ebenen, keine ständig sichtbare Griffleiste. Fokus und Tastaturbedienung für ausgewählte Segmente vorsehen; Entfernen eines Knickpunkts darf nicht die ganze Verbindung löschen.
- [x] Im Editor aktiv; Laufansicht und Subflow-Overlays eines Laufs bleiben schreibgeschützt. Unverändert testen: offene Ports, Klick zum Verbinden, Drag auf Block, Reconnect, Löschen, Mehrfachauswahl und Kontextmenü.

## 6. Lebenszyklus und Layoutwechsel

- [x] Umbenennen erhält Geometrie. Kopieren/Einfügen verschiebt Innenpunkte mit demselben Delta wie die kopierten Karten. Beim Auslagern eines Subflows interne Punkte ins neue Koordinatensystem überführen; an der Grenze nur noch passende Enden beibehalten. Entfernen hinterlässt keine verwaisten Angaben. Beim echten Reconnect nur die weiter passende Fixierung übernehmen, keine alten Knicke auf ein völlig neues Ziel zwingen.
- [x] „Kompakt“, „Horizontal“ und „Vertikal“ ordnen Karten neu und reparieren Verläufe. Keine stillschweigende globale Löschung manueller Wege. Wenn ein Weg nicht mehr sinnvoll ist, nur den problematischen Abschnitt ersetzen. Automatik pro Verbindung über das Menü. Keine allgemeine Undo-Infrastruktur als Nebenprojekt einführen.
- [x] Die Reparatur beim Abschluss von Blockbewegungen mit dem bestehenden `moved`-Pfad koordinieren. Ein Save während einer Vorschau darf keinen halben Verlauf schreiben. Erneutes Öffnen, Verwerfen, Wechsel von Workflow und Lauf mit gleichnamigen IDs prüfen.

## 7. Abnahme und Dokumentation

- [x] `node plugin/factory/tests/graph.mjs`, `node plugin/factory/tests/i18n.mjs`, anschließend alle UI-Tests und `dotnet test service/Factory.slnx`. `scripts/canvas-smoke.py` um echte Pointer-Sequenzen erweitern: ohne vorherigen Klick und ohne Alt ziehen, Knick hinzufügen und wieder entfernen, Escape, Reset, Speichern/Neuladen, Gruppentranslation, Zoom, unveränderte Deckkraft. Wo die Teststeuerung keine echten Pointer erzeugt, den Handtest ausdrücklich protokollieren.
- [ ] Manuelle Vergleichsrunde in einer isolierten Factory-Instanz: eine gerade Strecke über die Blockkante ziehen und zurück; Rückweg bei `issue-to-merge` versetzen und danach `review` geringfügig bewegen; gemeinsame Ausgänge und größere Testkarten bei mehreren Zoomstufen. Akzeptanz: kein unerwarteter Seitenwechsel, keine Änderung von `from/port/to`, kein Springen nach dem Loslassen, keine unbeabsichtigte Änderung an Nachbarlinien. Die Bedienung vor Feinschliff mit dem Nutzer anhand dieser Fälle prüfen.

  **Prüfprotokoll:** Im isolierten Desktop wurden Pointer-Ereignisse ohne Alt bei zwei Zoomstufen ausgelöst; die Browser-Capture-Methode wurde im Test ersetzt. Über die Kartenkante und zurück, Abbruch, Speichern, erneutes Laden und Reset bestanden. Im Beispiel `issue-to-merge` stimmten Vorschau und Endpfad überein: nach Verschieben von `review` um 5 Einheiten blieb die Rückspur auf y = −110, nur der Anfang wanderte von x = 1015 auf 1020. Größen, Hindernisse und gemeinsame Ausgänge sind zusätzlich geometrisch getestet. Offener Handtest: physische Maus, echtes Pointer Capture und Bediengefühl zusammen mit dem Nutzer; keine Installation im Nutzerprofil.

- [x] `docs/canvas.md`, `docs/workflow-reference.md`, Factory-Skill und deutsche Texte aktualisieren. In `scripts/doc-pictures.py` die Szene zum Seitenmenü aktualisieren und die Griff-/Vorschauansicht ergänzen, in `docs/operations.md` eintragen. Betroffene Bilder in beiden Themes mit `./scripts/doc-pictures.py --only …` aufnehmen, nur tatsächlich geänderte Ansichten übernehmen. Keine automatische Installation, Veröffentlichung oder Änderung an Nutzerworkflows.

## Separate Folgepakete – noch nicht Teil der Durchführung

**A. Größe pro Baustein.** Als Nächstes empfehlenswert. Bei Auswahl dezente Griffe an den Ecken, Mindestgröße für Titel/Ports/Status, Live-Vorschau, Rückkehr zur Inhaltsgröße. Breite und gewünschte Mindesthöhe pro Block getrennt von `layout[id] = [x,y]` speichern; gemessene Höhe darf für Inhalt größer sein. Beim Resize dieselbe Reparatur wie beim Verschieben nutzen. Größen müssen Kopieren, Umbenennen, Subflows und Layoutwechsel überstehen. Keine Größenänderung durch bloßen Zoom. Prüfen, ob der Host passende React-Flow-Griffe exportiert, bevor eigene gebaut werden.

**B. Optionale Kurzbeschreibung.** Danach separat bewerten. Freies `description`-Feld im Inspector, kein automatisches Wiederholen des Prompts. Wenn gesetzt, ersetzt die Kurzbeschreibung die heutige Detailzeile statt eine weitere Informationsschicht hinzuzufügen. Ein bis zwei Zeilen, vollständiger Text im Inspector; bei mehr Platz optional mehr anzeigen. Nicht an Agenten übermitteln und nicht als Verhalten werten. Ohne Beschreibung bleibt die heutige Darstellung. Mit echten kurzen und langen deutschen/englischen Texten sowie im Lauf prüfen.

**Entscheidung:** Zuerst die Schritte 1–7 umsetzen. Größenanfasser und Kurzbeschreibungen bleiben separate Folgepakete. Für die Routing-Arbeit ist keine endgültige Kartengröße erforderlich.
