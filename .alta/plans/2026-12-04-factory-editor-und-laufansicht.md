---
title: Factory-Service Stufe 2 – Editor und Laufansicht im Canvas
status: done
created: 2026-12-04
summary: Das Plugin factory-bridge bekommt einen Canvas, in dem Workflows im Format 2 gebaut, gestartet, beobachtet und freigegeben werden. Damit ist der neue Service ohne getippte Befehle bedienbar.
---

# Factory-Service Stufe 2 – Editor und Laufansicht im Canvas

Seit Stufe 1 laufen Workflows im Factory-Service, bedient werden sie aber nur über `alta flow …`, und ein Workflow entsteht von Hand als `workflow.json`. Nach dieser Stufe öffnest du im Projektmenü **Factory Flow**, baust dort einen Workflow aus Bausteinen, startest ihn, siehst ihm beim Laufen zu und gibst frei.

Die Reihenfolge der Schritte liefert früh etwas Benutzbares: zuerst die Laufansicht für vorhandene Workflows, danach das Bearbeiten.

## Was sich ändert

### Ein Canvas im Plugin `factory-bridge`

Das Plugin bleibt die Brücke und bekommt zusätzlich einen Projekt-Canvas. Der Canvas spricht nur mit dem Plugin, das Plugin reicht an den Service weiter:

```mermaid
flowchart LR
  C["Canvas-Skript<br>plugin/factory-bridge/ui/flow.js<br>React Flow"] -- "alta.rpc" --> P["Plugin factory-bridge"]
  P -- "SignalARRR" --> S["Factory-Service"]
  S -- "liest und schreibt" --> W[/".alta/factory/workflows/<name>/"/]
  S -- "RunChanged" --> P
  P -- "PublishAsync" --> C
  C -- "alta.host.openFile" --> E["CodeAltas Code-Editor"]
```

| Bereich | Inhalt |
| --- | --- |
| Kopfzeile | Auswahl des Workflows, **Neuer Workflow**, **Speichern**, Stand der Verbindung zum Service |
| Fläche | Der Graph mit `start`, `end` und den Bausteinen; Verbindungen ziehen, Bausteine verschieben |
| Palette | **Skript**, **Kommandozeile**, **Warten** |
| Inspektor | Eigenschaften des gewählten Bausteins, **Skript öffnen** |
| Läufe | Auftrag eingeben und starten; Liste der Läufe; am gewählten Lauf der Stand je Baustein, Freigabe, neuer Versuch, Ausgabe |

Der Canvas heißt bis Stufe 4 **Factory Flow**, damit er neben dem bisherigen **Factory** unterscheidbar ist.

### Das Format bekommt zwei Angaben für den Editor

```json
{
  "version": 2,
  "blocks": [
    { "id": "judge",    "type": "script",  "file": "judge.ts", "ports": ["many", "few"] },
    { "id": "lint",     "type": "command", "command": "pnpm lint", "join": "all" },
    { "id": "approval", "type": "wait",    "ports": ["approve", "revise"] }
  ],
  "connections": [ { "from": "judge", "port": "many", "to": "lint" } ],
  "layout": { "start": [0, 80], "judge": [220, 80], "lint": [460, 40], "approval": [700, 80], "end": [940, 80] }
}
```

- **`ports` an einem Skript-Baustein.** Der Editor muss die Ausgänge kennen, um sie zu zeichnen. Heute ergeben sie sich nur aus den Verbindungen. Fehlt `ports`, gilt weiter das: Dateien aus Stufe 1 bleiben gültig, und der Editor schreibt die Angabe beim Speichern dazu. Ein genannter Port ohne Verbindung ist ein Fehler, wie beim Warte-Baustein.
- **`layout`.** Die Positionen auf der Fläche. Der Service liest sie nicht aus; fehlen sie, ordnet der Editor an.

### Was der Editor für Format 2 können muss

| Fall | Verhalten |
| --- | --- |
| Zweite Verbindung am selben Ausgang | Wird hinzugefügt: Beide Ziele starten gleichzeitig. Der bisherige Editor ersetzt die erste. Ersetzt wird nur noch, wenn man das Ende einer Verbindung auf ein anderes Ziel zieht. |
| `join` | Im Inspektor ein Schalter **Auf alle eingehenden Äste warten**, sobald ein Baustein mehr als eine eingehende Verbindung hat. Der Baustein zeigt es mit einem Zeichen. |
| Ports eines Skripts | Im Inspektor eine Liste, die man ergänzt und kürzt. Jeder Port wird ein Ausgang am Baustein. |
| Ports eines Warte-Bausteins | Dieselbe Liste. In der Laufansicht wird jeder Port ein Knopf. |
| `start` und `end` | Immer vorhanden, nicht löschbar. `start` hat den einen Ausgang `next`. |

### Der Service liest und schreibt die Workflow-Dateien

Der Service kennt das Format und prüft es schon. Deshalb liest und schreibt er auch; das Plugin kennt das Format nicht und reicht nur durch. Neue Aufrufe in `plugin/factory-bridge/Contracts.cs`:

```csharp
public sealed record Message(string De, string En);
public sealed record WorkflowSummary(string Name, string? DisplayName, int Errors);
public sealed record WorkflowDocument(string Name, string Version, JsonElement Definition, Message[] Errors);
public sealed record SaveResult(string Version, Message[] Errors, bool Conflict);

public interface IFactoryService
{
    // … wie bisher, dazu:
    Task<WorkflowSummary[]> ListWorkflows(string projectDirectory);
    Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name);
    Task<SaveResult> SaveWorkflow(string projectDirectory, string name, JsonElement definition, string? expectedVersion);
    Task<RunInfo> GetRun(string runId, bool includeOutputs);
    Task<string?> GetBlockOutput(string runId, string block, int round);
}

// Bisher IAgentHost: was der Service dem Plugin sagt.
public interface IFactoryClient
{
    Task StartAgent(AgentRequest request);
    Task RunChanged(string runId, string project);
}
```

- **Speichern schreibt auch dann, wenn die Prüfung Fehler meldet.** Ein halbfertiger Workflow geht nicht verloren; starten lässt er sich erst ohne Fehler. `SaveResult.Errors` nennt, was fehlt.
- **`Version`** ist ein Hash von `workflow.json`. Hat sich die Datei seit dem Lesen geändert, etwa weil ein Agent sie bearbeitet hat, schreibt `SaveWorkflow` nicht und meldet `Conflict`. Der Canvas bietet dann **Neu laden** oder **Überschreiben** an.
- **Ein neuer Skript-Baustein** bekommt beim Speichern seine Datei aus einer Vorlage, falls sie fehlt. Vorhandene Skripte fasst der Service nie an.
- **Geschrieben wird nur unter** `<Projekt>/.alta/factory/workflows/<name>/`. Namen mit Pfadzeichen weist der Service ab, wie heute schon beim Lesen.

### Typdefinitionen für Skripte

Der Service schreibt beim Speichern zwei Dateien nach `.alta/factory/workflows/`, wenn sie fehlen oder veraltet sind:

```ts
// modules.d.ts – erzeugt vom Factory-Service aus seinen Modulen. Nicht bearbeiten.
declare module 'cli' {
  export function Run(command: string): Promise<CliResult>;
}
declare module 'agent' {
  export function Ask(prompt: string, options?: { profile?: string; tier?: string }): Promise<AgentAnswer>;
}
```

Dazu ein `tsconfig.json`, das den Ordner zu einem TypeScript-Projekt macht. Die Deklarationen entstehen mit `Cocoar.JsEval.TsDefinition` 5.0.1 aus den Modulklassen; im Versuch lieferte das bereits Zeilen wie die erste.

CodeAltas Code-Editor macht daraus keine Vorschläge: Der Desktop-Test zeigte, dass er TypeScript nur einfärbt. Die Dateien bleiben, weil Agenten sie lesen und ein Editor wie VS Code sie nutzt. Der Inspektor zeigt zusätzlich unter **Module** die Deklarationen an, damit man sie beim Schreiben vor Augen hat.

### Die Laufansicht bleibt aktuell, ohne zu fragen

Der Service meldet jede Änderung eines Laufs mit `RunChanged` an das Plugin der Verbindung, die den Lauf gestartet hat. Das Plugin gibt sie mit `canvas.Rpc.PublishAsync("run.changed", …)` an die offenen Canvases des Projekts. Das Skript liest daraufhin den Lauf neu.

Ein Ereignis kann verloren gehen, etwa bei verdecktem Tab. `useRpc` liest ohnehin neu, wenn der Tab sichtbar wird oder die Verbindung wiederkommt; zusätzlich liest das Skript einen laufenden Lauf alle zehn Sekunden.

Die Grenzen des Canvas (8 Aufrufe gleichzeitig, 30 Sekunden, 1 MiB je Nachricht) bestimmen zwei Dinge:

- Die Laufliste und der Stand eines Laufs kommen ohne Ausgaben (`includeOutputs: false`). Eine Ausgabe wird erst geladen, wenn man den Baustein anklickt, und für die Anzeige auf 200 KiB gekürzt.
- Das Skript ruft nacheinander auf, nie eine Liste von Aufrufen zugleich.

### Zwei Sprachen

- **Oberfläche:** `plugin/factory-bridge/ui/i18n.js` nach dem Muster von `ui/i18n.js`: englische Quelltexte, deutsche Übersetzung, die Sprache folgt dem Fenster.
- **Meldungen des Service:** Was der Service selbst formuliert (Fehler der Prüfung, „Der Service endete, während …“), trägt er als `Message` mit beiden Sprachen, auch in der Datenbank. Der Canvas wählt die Sprache des Fensters, `alta flow` die des Hosts. Freier Text wie die Fehlermeldung eines Skripts oder die Ausgabe eines Tools bleibt, wie er ist.

### Was aus dem bisherigen Editor übernommen wird

Aus `ui/factory.js` kommen die Teile, die den Graphen zeichnen: der Baustein mit seinen Anschlüssen (`Block`, `pins`, `pinOffset`, `targetSide`), das Anordnen (`arranged`) und `ui/styles.js`. Sie werden nach `plugin/factory-bridge/ui/` kopiert und auf Format 2 umgestellt; `ui/` selbst bleibt unverändert.

Nicht übernommen wird, was an der alten Engine hängt: Modellprofile, Pool, Lernvorschläge, Abschlussbericht und das Zusammenführen von Entwürfen (`ui/draft.js`).

### Auslieferung

Das Plugin ist dann ein Ordner mit `plugin.cs`, `Contracts.cs`, `Canvas.cs` und `ui/*.js`. `plugin.cs` bindet die C#-Dateien mit `#:include` ein, der Canvas nennt sein Skript mit `PluginScript.File("ui/flow.js")`, und dessen Importe wie `./i18n.js` liegen daneben. So liefert auch das bisherige Plugin seinen Editor aus.

Installiert wird weiter durch Kopieren. Ein Skript erspart den Tippfehler:

```sh
./scripts/install-bridge.sh        # kopiert plugin/factory-bridge nach ~/.alta/plugins/, entfernt dort Veraltetes
# danach in CodeAlta: alta plugin reload factory-bridge
```

## Schritte

- [x] 1. Canvas-Gerüst und Auslieferung: `plugin/factory-bridge/Canvas.cs` mit dem Projekt-Canvas `flow` („Factory Flow“), `ui/flow.js` zeigt vorerst nur den Stand der Verbindung zum Service. `scripts/install-bridge.sh`. Geprüft: Nach Installieren und Reload öffnet sich der Canvas aus dem Projektmenü und zeigt „verbunden“.
- [x] 2. Typdefinitionen: `Cocoar.JsEval.TsDefinition` 5.0.1 in den Service, `modules.d.ts` und `tsconfig.json` erzeugen, Test auf den Inhalt. Dann im Desktop `demo/.alta/factory/workflows/review-lint/security.ts` öffnen und prüfen, ob `cli.` Vorschläge bringt. Ergebnis in dieser Datei unter „Entscheidungen“ eintragen.
- [x] 3. Format und Service: `ports` an Skript-Bausteinen und `layout` in `service/Factory.Service/Definitions.cs`; `ListWorkflows`, `ReadWorkflow`, `SaveWorkflow` mit Version, Konflikt und Vorlage für neue Skripte; `GetRun(includeOutputs)`, `GetBlockOutput`. Tests: Datei aus Stufe 1 ohne `ports` bleibt gültig. Genannter Port ohne Verbindung ist ein Fehler. Speichern mit Fehlern schreibt und meldet sie. Geänderte Datei ergibt `Conflict`. Vorhandenes Skript bleibt unberührt. Ein Name mit `..` wird abgewiesen.
- [x] 4. Ereignis `RunChanged`: `IAgentHost` wird `IFactoryClient`, der Service meldet nach jedem Speichern eines Laufs, das Plugin gibt an offene Canvases weiter. Test im Service: Start, Abschluss eines Bausteins, Fehler und Ende melden je einmal an die Verbindung des Laufs.
- [x] 5. Laufansicht: Workflow wählen, Graph nur lesend zeichnen (mit `layout` oder angeordnet), Auftrag eingeben und starten, Laufliste, Stand je Baustein in Farbe, Knöpfe für die Ports eines wartenden Bausteins mit Notiz, **Neuer Versuch** an einem gescheiterten Baustein, Ausgabe bei Klick. Geprüft: Der Beispiel-Workflow `review-lint` läuft vom Start bis zur Freigabe nur mit der Maus, und die Ansicht ändert sich ohne Neuladen.
- [x] 6. Editor: Palette, Bausteine anlegen und löschen, Verbindungen nach der Tabelle oben, Inspektor (ID, Kommando, Datei, Ports, `join`), **Speichern** mit Fehlerliste und Markierung am Baustein, Konflikt-Dialog, **Neuer Workflow**, **Skript öffnen** über `alta.host.openFile`. Je nach Ergebnis von Schritt 2 der Abschnitt **Module**.
- [x] 7. Zwei Sprachen: `Message` im Service für Prüf- und eigene Laufmeldungen, `ui/i18n.js` mit allen Texten des Canvas, `alta flow` in der Sprache des Hosts. Tests: `plugin/factory-bridge/tests/i18n.mjs` nach dem Muster von `tests/i18n.mjs` (jeder Text hat eine deutsche Fassung mit denselben Platzhaltern). Im Service je eine Meldung in beiden Sprachen.
- [x] 8. Doku: `service/README.md` um den Canvas, `ports`, `layout` und die Typdefinitionen ergänzen; der Abschnitt zum Plugin nennt `scripts/install-bridge.sh`.
- [x] 9. Desktop-Test nach der Liste unten, Ergebnis als neuer Abschnitt in `docs/desktop-4.5.5-service.md`.

## Wie es geprüft wird

- [x] `dotnet test service` endet ohne Fehler.
- [x] `for f in plugin/factory-bridge/ui/*.js; do node --check "$f"; done` und `node plugin/factory-bridge/tests/i18n.mjs` enden ohne Fehler.
- [x] Desktop, das Ziel der Stufe: In einem Projekt ohne Workflows **Neuer Workflow**, ein Skript-Baustein und ein Warte-Baustein, verbinden, speichern, Skript öffnen und zwei Zeilen ändern, starten, freigeben. Kein Befehl wird getippt, und der Lauf endet als `finished`.
- [x] Desktop: Von `start` zwei Verbindungen zu zwei Skript-Bausteinen ziehen, beide in einen Kommandozeilen-Baustein mit eingeschaltetem **Auf alle eingehenden Äste warten** führen. Beim Lauf arbeiten beide Skripte gleichzeitig, das Kommando startet erst nach beiden.
- [x] Desktop: Während ein Lauf arbeitet, wechselt der Stand der Bausteine im Canvas ohne Zutun.
- [x] Desktop: `workflow.json` außerhalb des Canvas ändern, dann im Canvas speichern. Der Konflikt wird gemeldet, **Neu laden** zeigt die Änderung.
- [x] Desktop: Sprache des Fensters auf Englisch stellen. Oberfläche und Prüfmeldungen wechseln, ohne dass ein ungespeicherter Entwurf verloren geht. Geprüft über die Sprachangabe des Testfensters, nicht über die Einstellung von CodeAlta.
- [x] Ein Workflow aus Stufe 1 (`demo/.alta/factory/workflows/review-lint`) öffnet sich, lässt sich speichern und läuft danach unverändert.
- [x] `git status` unter `src/`, `ui/` und `tests/` bleibt leer.

## Entscheidungen

| Entscheidung | Wahl | Grund |
| --- | --- | --- |
| Wer liest und schreibt die Workflow-Dateien? | Der Service. | Format und Prüfung liegen an einer Stelle. Das Plugin bleibt dünn. |
| Speichern bei Fehlern? | Ja, mit Fehlerliste. Starten nur ohne Fehler. | Ein halbfertiger Workflow soll nicht verloren gehen. |
| Gleichzeitige Änderung von außen | Konflikt melden, neu laden oder überschreiben. Kein Zusammenführen. | Agenten bearbeiten Workflows als Dateien. Das Zusammenführen aus `ui/draft.js` diente den Lernvorschlägen der alten Factory. |
| Ports eines Skripts | In `workflow.json` genannt; ohne Angabe aus den Verbindungen. | Der Editor muss sie zeichnen, und alte Dateien bleiben gültig. |
| Positionen | In `workflow.json` unter `layout`. | Eine Datei je Workflow, und der eingefrorene Lauf zeigt dasselbe Bild. |
| Laufansicht aktuell halten | Ereignis vom Service, dazu Lesen alle zehn Sekunden bei laufendem Lauf. | Ereignisse eines Canvas werden nicht aufbewahrt. |
| Ausgaben in der Laufansicht | Erst bei Klick, gekürzt auf 200 KiB. | Eine Nachricht an den Canvas darf 1 MiB nicht überschreiten. |
| Erzeugte `modules.d.ts` und `tsconfig.json` | Liegen im Repository und werden nicht ignoriert. | Agenten und andere Editoren finden sie auch, wenn der Service nicht läuft. Du kannst sie jederzeit in `.gitignore` aufnehmen. |
| Name des Canvas | „Factory Flow“ mit der Kennung `flow`, bis Stufe 4. | Neben dem bisherigen „Factory“ unterscheidbar. |
| Vorschläge im Editor von CodeAlta | Keine. Der Inspektor zeigt die Deklarationen unter **Module**. | Der Editor färbt TypeScript nur ein: `cli.` brachte im Desktop-Test keine Liste. |

### Bei der Umsetzung entschieden

| Entscheidung | Wahl | Grund |
| --- | --- | --- |
| `WorkflowDocument.Definition` | Der Text von `workflow.json` statt `JsonElement`, dazu `Modules` mit den Deklarationen. | Der Canvas bekommt die Datei, wie sie ist, und braucht für **Module** keinen zweiten Aufruf. |
| `modules.d.ts` | Aus `Cocoar.JsEval.TsDefinition`, vom Service nachbearbeitet. | Die erzeugten Dateien enthalten ungültige `constructor(...)`-Zeilen und einen 175 KB großen Abzug von `System`. |
| Verbindungsabbruch zwischen Canvas und Plugin | Jeder Aufruf trägt eine Kennung, der Canvas wiederholt ihn, das Plugin beantwortet dieselbe Kennung nur einmal. Ereignisse abonniert der Canvas nach einem Abbruch neu. | Mit zwei Fenstern trennt CodeAlta die Verbindung immer wieder (Task `m2c5` im Projekt CodeAlta): Der Aufruf wurde ausgeführt, die Antwort ging verloren. |
| Speichern desselben Inhalts | Kein Konflikt, auch wenn die erwartete Version nicht passt. | Ein wiederholtes Speichern nach verlorener Antwort ist kein Konflikt. |
| Neuer Versuch nach eigenem Scheitern | Der Baustein beginnt von vorn und macht seine Aufrufe erneut. Nach einer Unterbrechung läuft weiter nur der abgebrochene Aufruf. | Mit den aufgezeichneten Ergebnissen scheiterte das Skript beim neuen Versuch immer gleich. Das ändert das Verhalten aus Stufe 1. |
| Verbindungen zurück | Laufen unterhalb der Bausteine; Beschriftungen stehen am Ausgang statt an der Linie. | Hinter den Bausteinen waren Schleifen kaum zu sehen. |
| Entwurf verwerfen | Knopf **Verwerfen** neben **Speichern**. | Mit ungespeicherten Änderungen sind Auswahl und **Neuer Workflow** gesperrt; ohne den Knopf blieb nur Speichern. |
| Stand eines Laufs | Ein Lauf, in dem nichts arbeitet und ein Baustein auf eine Person wartet, heißt im Canvas „wartet“. | Der Service führt ihn als `running`. |

## Risiken

- Mit zwei Fenstern trennt CodeAlta die Verbindung eines Canvas zum Plugin immer wieder, und ein zweites Fenster zeigt nach `alta plugin reload` das alte Skript, bis der Tab neu geöffnet wird. Der Canvas fängt den Abbruch ab; im Hauptfenster allein wurde er nicht geprüft.
- Mehrere Verbindungen am selben Ausgang sind in React Flow möglich, aber leicht zu übersehen. Der Ausgang zeigt deshalb die Zahl seiner Verbindungen, sobald es mehr als eine ist.
- `SaveWorkflow` schreibt in das Repository. Der Service schreibt nur unter `.alta/factory/workflows/` und nur über die mit dem Token gesicherte Verbindung.
- Das Umbenennen von `IAgentHost` ändert den Vertrag. Service und Plugin müssen zusammen aktualisiert werden; `scripts/install-bridge.sh` und ein Neustart des Service gehören deshalb zu jedem Update.

## Nicht Teil dieses Plans

- Session-Links, Klärung einer Rückfrage in der Session, Profile, Modellprofile, Worktrees, Start aus Issue oder Workitem, Abschlussbericht: Stufe 3.
- Umbenennen, Duplizieren und Archivieren von Workflows. Sie sind Ordner im Repository und lassen sich dort verwalten.
- Umwandeln bestehender Workflows im Format 1: Stufe 4.
- Ein eigener Code-Editor im Canvas.

<details><summary>Belege</summary>

- Canvas und Skript: `references/script-api.md` und `references/script-libraries.md` der Plugin-Dokumentation von CodeAlta 4.5.5. `@xyflow/react` 12.12.1, `react` und `codealta` sind die erlaubten Importe; `alta.rpc.invoke`, `subscribe` und `useRpc`; die Grenzen 8 Aufrufe, 30 Sekunden, 1 MiB; `alta.host.openFile(path, { line })`.
- Plugin-Seite: `PluginScript.File(path)` nennt eine Datei im Ordner des Plugins, Importe wie `./name.js` werden daneben ausgeliefert. `IPluginCanvasRpc` hat `Handle`, `Stream` und `PublishAsync`; Handler werden in `Open` angemeldet.
- Bisheriger Editor: `ui/factory.js` verwendet bereits `@xyflow/react`. In `connect` (Zeile 112) ersetzt er eine Verbindung mit demselben Ausgang; `arranged` (Zeile 164) ordnet an; `ui/i18n.js` und `tests/i18n.mjs` sind das Muster für die Texte.
- Typdefinitionen: Der Versuch unter `/Users/bwi/.alta/scratchpad/2026-12-04-elsa-spike-07a8cc/jseval/` erzeugte mit `TsDefinitionService` `export function Run(command: string): Promise<CliResult>;` für das Modul `cli`.
- Stand aus Stufe 1: `service/Factory.Service/Definitions.cs` (Format und Prüfung), `Bridge.cs` (Verträge im Service, `FactoryMethods.Answer`), `plugin/factory-bridge/plugin.cs`.

</details>
