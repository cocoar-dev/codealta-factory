---
title: Gruppen und Subflows im Factory-Workflow
status: in-progress
created: 2026-12-05
summary: Blöcke lassen sich zu zuklappbaren Gruppen zusammenfassen, und ein Workflow kann einen anderen als einen Block benutzen (Subflow). Die Gates der Sandbox werden so zu einem Block „Gates“, den man öffnen kann.
---

# Gruppen und Subflows im Factory-Workflow

Heute ist jeder Block ein eigener Knoten. Fünf Gates mit je einer `fail`-Kante zurück zu `implement` füllen eine ganze Zeile und zeichnen fünf Rückkanten. Wer dieselben Gates in einem zweiten Workflow will, muss sie kopieren.

Danach gibt es zwei Dinge:

- **Gruppen:** Blöcke eines Workflows werden zu einem benannten Container. Zugeklappt sieht man einen Knoten „Gates“ mit einer `fail`-Kante statt fünf. Aufgeklappt sieht man die Blöcke wie heute. In der Laufansicht zeigt die zugeklappte Gruppe, was in ihr gerade passiert.
- **Subflows:** Ein eigener Workflow, etwa `quality-gates`, mit benannten Ausgängen (`pass`, `fail`). Andere Workflows benutzen ihn als einen Block. Ein neues Gate kommt dann an einer Stelle dazu und gilt für jeden Workflow, der den Subflow benutzt. In der Laufansicht kann man in den Subflow hineingehen.

## Was sich ändert

### Gruppen: nur Darstellung

Eine Gruppe steht in der `workflow.json` neben `layout`. Der Service prüft sie, führt aber nichts anders aus.

```json
"groups": [
  { "id": "gates", "label": "Gates", "blocks": ["format", "build", "lint", "architecture", "tests"], "collapsed": true }
]
```

Die Logik kommt in `ui/graph.js`, damit sie testbar bleibt. `viewOf(definition, open)` macht aus dem Workflow die Ansicht, die der Canvas zeichnet:

- Eine zugeklappte Gruppe wird ein Knoten vom Typ `group` an `layout[gruppe]`. Fehlt diese Position, steht er dort, wo sein erster Block steht.
- Kanten zwischen Blöcken der Gruppe verschwinden. Kanten nach außen werden zu Kanten der Gruppe und nach Port und Ziel zusammengefasst: `format.fail → implement` … `tests.fail → implement` ergeben eine Kante `gates —fail→ implement`, und `tests.pass → review` ergibt `gates —pass→ review`.
- `sidesOf` und `arrange` arbeiten auf der Ansicht. „Blöcke anordnen“ behandelt eine zugeklappte Gruppe deshalb wie einen Block.

Aufgeklappt bleiben die Blöcke, wo sie sind, und ein Rahmen mit Namen und Knopf zum Zuklappen liegt um sie. Zugeklappt bleibt dort eine Lücke, bis man neu anordnet. Der Canvas verschiebt nichts von selbst.

**In der Laufansicht** leitet `groupState(group, latest)` den Stand aus den Blöcken der Gruppe ab: fragt, läuft (mit dem Namen des laufenden Blocks, z. B. „läuft · architecture“), fehlgeschlagen, fertig oder noch nicht erreicht. Eine Kante der Gruppe gilt als genommen, wenn eine ihrer zusammengefassten Kanten genommen wurde. Ein Klick klappt auf.

**Im Editor** markiert man mehrere Blöcke (Rahmen ziehen oder Shift-Klick), und im Seitenpanel erscheint „Gruppe bilden“. Eine ausgewählte Gruppe hat Name, „Auflösen“ und „Zuklappen“. An einer zugeklappten Gruppe lassen sich keine Kanten ziehen: welcher Block innen gemeint ist, wäre unklar. Man klappt sie dafür auf.

### Subflows: einfügen beim Start

Ein Subflow ist ein gewöhnlicher Workflow des Projekts mit Blöcken vom neuen Typ `exit`. Die ID eines `exit` ist der Name des Ausgangs:

```json
// .alta/factory/workflows/quality-gates/workflow.json (gekürzt)
{
  "version": 2, "displayName": "Quality gates",
  "blocks": [
    { "id": "format", "type": "command", "command": "…" },
    { "id": "build", "type": "command", "command": "…" },
    { "id": "pass", "type": "exit" },
    { "id": "fail", "type": "exit" }
  ],
  "connections": [
    { "from": "start", "port": "next", "to": "format" },
    { "from": "format", "port": "pass", "to": "build" },
    { "from": "format", "port": "fail", "to": "fail" },
    { "from": "build", "port": "pass", "to": "pass" },
    { "from": "build", "port": "fail", "to": "fail" }
  ]
}
```

Ein anderer Workflow benutzt ihn mit einem Block vom neuen Typ `flow`. Seine Ports sind die Ausgänge des Subflows. Der Editor trägt sie ein, der Service prüft sie:

```json
{ "id": "gates", "type": "flow", "flow": "quality-gates", "ports": ["pass", "fail"] }
```

**Beim Start** fügt der Service den Subflow ein, bevor der Lauf seine Definition speichert. Elsa, Rundenlimit, Neustart, Wiederholen und Bericht sehen danach nur gewöhnliche Blöcke mit IDs wie `gates.build`:

```mermaid
flowchart LR
  subgraph Datei["github-issue-fix (Datei)"]
    I1[implement] --> G[gates: flow quality-gates]
    G -- pass --> R1[review]
    G -- fail --> I1
  end
  subgraph Lauf["Gespeicherte Definition des Laufs"]
    I2[implement] --> F[gates.format] -- pass --> B[gates.build]
    B -- pass --> R2[review]
    F -- fail --> I2
    B -- fail --> I2
  end
  Datei -- "Subflows.Expand beim Start" --> Lauf
```

Die Regeln des Einfügens (`service/Factory.Service/Subflows.cs`, aufgerufen von `WorkflowFiles.Load`, das nur der Start benutzt, [Bridge.cs](service/Factory.Service/Bridge.cs#L160)):

- Jede innere ID bekommt den Präfix `<flow-block>.`. Eine Kante in den `flow`-Block führt zu den Zielen von `start` des Subflows. Eine innere Kante zu `exit X` führt zu den Zielen des Ports `X` des `flow`-Blocks.
- Ein Subflow darf weitere Subflows benutzen, bis zu einer Tiefe von 5. Ein Zyklus (A benutzt B benutzt A) ist ein Fehler mit der Kette in der Meldung.
- Für die Einstellungen gilt: `worktree` und `maxRounds` bestimmt der äußere Workflow. Der `context` des Subflows wird den Aufträgen seiner Agenten vorangestellt. Sein `defaultModelProfile` gilt für seine Agenten, die kein eigenes Modell wählen.
- Die eingefügte Definition bekommt für jeden Subflow einen Eintrag in `groups`, mit `flow` und der inneren Definition (ohne Skripte). Daraus zeichnet die Laufansicht den Subflow als zugeklappte Gruppe und kann hineingehen.

Weil der Lauf seine Definition beim Start speichert, ändert eine spätere Änderung am Subflow nichts an einem laufenden Lauf. Das gilt heute schon für jeden Workflow. Ein Block im Subflow wird wie jeder andere wiederholt: `alta flow retry <lauf> gates.build`.

Ein Subflow lässt sich auch allein starten, etwa um die Gates zu prüfen. Ein `exit` wirkt dann wie `end`, und der Bericht nennt den Ausgang.

**Im Editor** gibt es in der Palette „Subflow“ mit Auswahl des Workflows und „Ausgang“. Ein `flow`-Block zeigt „↳ quality-gates“ und einen Knopf „Öffnen“, der den Subflow im Editor öffnet, mit einem Weg zurück. Damit der Editor die Ausgänge kennt, liefert `ListWorkflows` sie mit: `WorkflowSummary` bekommt `Exits`.

**In der Laufansicht** ist ein Subflow eine zugeklappte Gruppe mit dem Stand seines Inneren. „Hineingehen“ zeigt die innere Definition mit den Ständen der Blöcke `gates.*` und einer Brotkrume „github-issue-fix › gates“. Aufklappen an Ort und Stelle gibt es für Subflows nicht: Die Positionen des Subflows stammen aus einer anderen Datei und würden die äußeren Blöcke überdecken.

## Schritte

**Teil 1: Gruppen**

- [x] 1. `GroupDefinition(Id, Label, Blocks, Collapsed)` und `Groups` in `WorkflowDefinition` ([Definitions.cs](service/Factory.Service/Definitions.cs)). `Errors` prüft: Die ID folgt der Regel der Block-IDs und gehört keinem Block, die Blöcke gibt es, und kein Block ist in zwei Gruppen. Tests in `DefinitionTests.cs`.
- [x] 2. `viewOf`, `groupState`, `group`, `ungroup`, `setCollapsed` in [graph.js](plugin/factory-bridge/ui/graph.js). `arrange` und `sidesOf` laufen auf der Ansicht. Tests in [graph.mjs](plugin/factory-bridge/tests/graph.mjs): Kanten zusammengefasst, Stand der Gruppe in jedem Fall, Anordnen mit zugeklappter Gruppe.
- [x] 3. Canvas ([flow.js](plugin/factory-bridge/ui/flow.js)): Knoten `group` mit Anzahl der Blöcke und innerem Stand, Rahmen um eine aufgeklappte Gruppe, Mehrfachauswahl und „Gruppe bilden“, Inspector der Gruppe, keine Kanten an einer zugeklappten Gruppe. Laufansicht: Klick klappt auf, und die Ansicht „wo der Lauf steht“ nimmt die Gruppe statt ihres inneren Blocks. Texte in `i18n.js`, Stile in `styles.js`.
- [x] 4. Sandbox: Gruppe „Gates“ um die fünf Gates in `github-issue-fix`, zugeklappt, neu angeordnet. Commit in der Sandbox.

> Abweichung nach dem ersten Bau, auf Wunsch des Users: Eine Gruppe klappt nicht mehr an Ort und Stelle auf. Ihr Inneres, und in der Laufansicht das eines Subflows, öffnet sich in einer Ebene über dem Board (`insideOf` in `graph.js`), mit einer Brotkrume. Damit entfallen `collapsed`, `setCollapsed` und der Rahmen um eine offene Gruppe.

> Abweichung: Damit eine Kante in eine andere Zeile nicht durch die Blöcke ihrer eigenen Zeile läuft, verlässt sie ihren Block jetzt unten oder oben (`sidesOf`). Vorher galt das nur, wenn das Ziel fast senkrecht darunter lag.

**Teil 2: Subflows**

> Ergebnis von Schritt 6: Elsa nimmt IDs mit Punkt an, es bleibt bei `gates.build`. Ein Workflow mit Ausgängen zeigt im Canvas kein `end`, solange nichts dorthin führt.

- [x] 5. Blocktypen `flow` (`Flow`, `Ports`) und `exit` in `Definitions.cs`. `Errors` bekommt einen Leser für die anderen Workflows des Projekts und prüft: Der Subflow existiert, die Ports gleichen seinen Ausgängen, der Name eines Ausgangs ist eindeutig, und es gibt keinen Zyklus. Tests in `DefinitionTests.cs` und `WorkflowFileTests.cs`.
- [x] 6. Prüfen, dass Elsa IDs mit Punkt annimmt (Test in `FlowTests.cs`). Falls nicht, bekommen die eingefügten IDs ein anderes Trennzeichen. Das entscheidet sich hier, bevor Schritt 7 darauf baut.
- [x] 7. `Subflows.Expand` in `service/Factory.Service/Subflows.cs`, aufgerufen von `WorkflowFiles.Load`: Präfix, Kanten wie oben, Kontext und Modellprofil, Tiefe 5, `groups`-Eintrag mit innerer Definition. Ein Lauf eines Workflows mit `exit` endet am Ausgang wie an `end`. Tests: Abbildung der Kanten, ein verschachtelter Subflow, Zyklus, `start` direkt zu einem Ausgang.
- [x] 8. Lauf-Tests in `EngineTests.cs` und `AgentTests.cs`: Ein Gate im Subflow scheitert und führt zum äußeren `implement`, das Rundenlimit zählt je innerem Block, Wiederholen von `gates.build`, Neustart des Service mitten im Subflow, eine Änderung am Subflow nach dem Start ändert den Lauf nicht, der Bericht nennt die inneren Blöcke.
- [x] 9. `WorkflowSummary` bekommt `Exits` ([Contracts.cs](plugin/factory-bridge/Contracts.cs)), `ListWorkflows` füllt es.
- [x] 10. `portsOf` und `addBlock` für `flow` und `exit` in `graph.js`, mit Tests.
- [x] 11. Canvas: Palette „Subflow“ und „Ausgang“, Inspector mit Auswahl des Workflows (setzt `flow` und `ports`), „Öffnen“ mit Weg zurück. Laufansicht: Subflow als Gruppe, Hineingehen mit Brotkrume.
- [x] 12. Sandbox: Workflow `quality-gates` mit den fünf Gates und den Ausgängen `pass` und `fail`. `github-issue-fix` benutzt ihn als Block `gates`, die Gruppe aus Schritt 4 fällt weg. Commit in der Sandbox.
- [x] 13. Doku: Gruppen, Subflows und ihre Regeln in `service/README.md` und `docs/desktop-4.5.5-service.md`.

## Wie es geprüft wird

- [x] `dotnet test service/Factory.slnx` ist grün, mit den neuen Tests aus den Schritten 1, 5–8.
- [x] `node plugin/factory-bridge/tests/graph.mjs` ist grün, mit den Tests aus den Schritten 2 und 10.
- [x] Canvas im Hauptfenster, Editor: in der Sandbox eine Gruppe zeigen und öffnen (Ebene), einen Subflow einsetzen, öffnen und zurückkehren; Bildschirmfotos geprüft. Gruppe bilden über Mehrfachauswahl, anordnen und auflösen sind nur durch die Tests von `graph.js` gedeckt, nicht im Fenster.
- [x] Ein echter Lauf in der Sandbox mit den Gates als Subflow, mit Issue #3 (Architektur-Falle) oder #4 (Frontend). Geprüft wird: Der Lauf geht durch `gates.*`, bei einem Fehler zurück zu `implement`. In der Laufansicht zeigt die zugeklappte Gruppe den laufenden Gate, und Hineingehen zeigt die Stände. Der Bericht nennt die inneren Blöcke.
- [x] `quality-gates` allein gestartet endet an `pass` und sagt das im Bericht.

## Entscheidungen

| Entscheidung | Wahl | Warum |
| --- | --- | --- |
| Wo eine Gruppe lebt | In der `workflow.json`, vom Service nur geprüft | Sie ist Darstellung. Die Ausführung bleibt, wie sie ist. |
| Wie ein Subflow läuft | Beim Start eingefügt, IDs `gates.build` | Elsa, Rundenlimit, Neustart, Wiederholen und Bericht bleiben unverändert. Ein eigener Lauf pro Subflow bräuchte Lauf-Verschachtelung im ganzen Service. |
| Ausgänge eines Subflows | Blöcke vom Typ `exit`, die ID ist der Port | Im Editor sichtbar wie `end`, und eindeutig benannt |
| Einstellungen des Subflows | `worktree` und `maxRounds` vom äußeren Workflow, `context` und `defaultModelProfile` für die eigenen Agenten | Ein Lauf hat einen Worktree und ein Limit. Was der Subflow über seine Agenten weiß, gehört zu ihm. |
| Geöffnete Gruppe und Subflow (vom User nach dem ersten Bau geändert) | Das Innere öffnet sich in einer Ebene über dem Board, mit Platzhaltern für die Bausteine draußen; auf dem Board ist eine Gruppe immer ein Knoten | Aufklappen an Ort und Stelle verschob den ganzen Workflow: Positionen passen nie zugleich für zu und auf |
| Kanten an einer Gruppe | Auf dem Board gesperrt, in der Ebene der Gruppe möglich | Welcher Block innen gemeint ist, wäre auf dem Board unklar |
| Zustand „zugeklappt“ | Entfällt mit der Ebene: `collapsed` gibt es nicht mehr | Eine Gruppe ist auf dem Board immer zu |
| Gruppe in der Laufansicht bei Frage oder Fehler (vom User entschieden) | Geht nicht von selbst auf: zeigt „?“ beziehungsweise „fehlgeschlagen“ und den Namen des Blocks | Die Ansicht springt nicht unter der Hand |
| Subflow allein starten (vom User entschieden) | Möglich: ein `exit` wirkt wie `end`, der Bericht nennt den Ausgang | Die Gates lassen sich so für sich prüfen |

## Risiken

- **IDs mit Punkt:** Elsa, die Session-Titel der Agenten und `alta flow retry` sehen zum ersten Mal einen Punkt in einer Block-ID. Schritt 6 prüft das zuerst, bevor etwas darauf baut.
- **`flow.js` wird größer:** Es hat heute rund 600 Zeilen. Die Logik von Gruppen und Ansicht kommt nach `graph.js`, der Canvas zeichnet nur. Wird `flow.js` dennoch unübersichtlich, kommt die Darstellung der Gruppen in eine eigene Datei `ui/groups.js`.
- **Das installierte Plugin** unter `~/.alta/plugins/factory-bridge` ist eine Kopie. Nach jedem Schritt am Canvas muss es kopiert und neu geladen werden, sonst prüft man das alte Skript.

## Nicht enthalten

- Subflows aus anderen Projekten oder eine projektübergreifende Bibliothek von Workflows
- Parameter für Subflows, etwa ein Befehl, den der äußere Workflow übergibt
- Parallele Zweige mit Join innerhalb der Gates. Ob ein Join richtig zurückgeht, wenn ein Zweig scheitert, ist eine eigene Frage.
- ReSharper als Gate. Kommt später in `quality-gates` dazu, und das ist dann eine Änderung an einer Stelle.

<details><summary>Grundlagen aus dem Code</summary>

- Der Lauf speichert seine Definition als JSON beim Start (`Engine.Start`, `RunRow.Definition`). Alle späteren Schritte lesen sie von dort (`Engine.Definition(run)`). Eingefügte Blöcke sind deshalb für Resume, Retry, Cancel und Report gewöhnliche Blöcke.
- `FlowRunner.Build` baut die Elsa-Aktivitäten nur aus `Id`, `Join` und den Kanten, und die Identität des Workflows ist ein Hash davon. Ein eingefügter Subflow ergibt eine andere Identität, also wird ein alter Zustand nie auf einem anderen Graphen fortgesetzt.
- `WorkflowFiles.Load` wird nur beim Start benutzt ([Bridge.cs](service/Factory.Service/Bridge.cs#L160)). Editor und Liste lesen über `Read` und sehen die Datei, wie sie ist.
- Die Ergebnisse früherer Blöcke erreichen Agenten und Skripte unter der vollen Block-ID (`BlockContext.Outputs`), innerhalb eines Subflows also als `gates.build`.
- `graph.js` hat seit `b59596e` `depthsOf`, `arrange` (Schlange) und `sidesOf`. Die Ansicht mit Gruppen setzt davor an, sodass beide unverändert auf der Ansicht arbeiten.

</details>
