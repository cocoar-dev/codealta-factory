---
title: Factory als lokaler Service mit Elsa – Stufe 1, der Durchstich
status: done
created: 2026-12-04
summary: Ein eigener Factory-Prozess führt Workflows als echte Elsa-Workflows mit Skript-Bausteinen aus, das Plugin wird zur Brücke für Agenten-Sessions. Stufe 1 baut den schmalsten Weg, der mit echten Sessions von Anfang bis Ende läuft; die heutige Factory bleibt dabei unberührt.
---

# Factory als lokaler Service mit Elsa – Stufe 1, der Durchstich

Heute läuft die ganze Factory im Plugin: eine eigene Engine, Elsa nur für Prompt-Folgen, gebunden an die .NET- und Bibliotheksversionen von CodeAlta. Nach diesem Umbau gibt es zwei Teile: einen Factory-Prozess, der neben CodeAlta läuft und Workflows als echte Elsa-Workflows ausführt, und ein dünnes Plugin, das ihm Agenten-Sessions besorgt.

Dieser Plan wird bis zum Ende von Stufe 1 ausgeführt. Danach läuft ein Workflow aus dem Repository mit Skript-, Kommandozeilen- und Warte-Baustein über echte Sessions, übersteht Plugin-Reload und Service-Neustart und ist durch Tests gedeckt. Die Stufen 2 bis 5 stehen unten als Fahrplan und bekommen je einen eigenen Plan.

## Was sich ändert

### Zwei Teile statt einem

```mermaid
flowchart LR
  subgraph F["Factory-Prozess (einer pro Rechner, läuft dauerhaft)"]
    E[Elsa: Ablauf] --> R[Baustein-Ausführung:<br>Skripte mit JsEval, CLI-Tools]
    E --- DB[(SQLite: Läufe, Zustand,<br>Ausgaben, Aufrufe)]
  end
  subgraph C["CodeAlta"]
    P[Plugin: Brücke,<br>später Editor und Laufansicht] --> S[Agenten-Sessions]
  end
  W[/".alta/factory/workflows/ im Repository"/] --> E
  R -- "Agenten-Turn ausführen" --> P
  P -- "Antwort" --> R
  P -- "Lauf starten, Stand lesen, freigeben" --> E
```

- **Factory-Prozess** unter `service/Factory.Service`: ein normales ASP.NET-Projekt auf `net10.0` mit Elsa, Cocoar.JsEval und der Datenbank. In Stufe 1 startest du ihn von Hand: `dotnet run --project service/Factory.Service`.
- **Plugin** unter `plugin/factory-bridge/plugin.cs`: verbindet sich beim Laden mit dem Prozess, verbindet sich nach einer Unterbrechung von selbst wieder und führt dessen Agentenaufträge als CodeAlta-Sessions aus.

Die heutige Factory (`src/`, `ui/`, `tests/`, Plugin `factory`) bleibt bis Stufe 4 unverändert und benutzbar.

### Ein Workflow ist ein Ordner im Repository

Projekt-Workflows liegen weiter unter `.alta/factory/workflows/`, neu als Ordner mit einer Beschreibung und einer Datei je Skript:

```text
.alta/factory/workflows/review-lint/
  workflow.json
  security.ts
  usability.ts
```

```json
{
  "version": 2,
  "displayName": "Review und Lint",
  "blocks": [
    { "id": "security",  "type": "script",  "file": "security.ts" },
    { "id": "usability", "type": "script",  "file": "usability.ts" },
    { "id": "lint",      "type": "command", "command": "pnpm lint", "join": "all" },
    { "id": "approval",  "type": "wait",    "ports": ["approve", "revise"] }
  ],
  "connections": [
    { "from": "start",     "port": "next",    "to": "security" },
    { "from": "start",     "port": "next",    "to": "usability" },
    { "from": "security",  "port": "next",    "to": "lint" },
    { "from": "usability", "port": "next",    "to": "lint" },
    { "from": "lint",      "port": "pass",    "to": "approval" },
    { "from": "lint",      "port": "fail",    "to": "security" },
    { "from": "approval",  "port": "approve", "to": "end" },
    { "from": "approval",  "port": "revise",  "to": "security" }
  ]
}
```

Zwei Verbindungen am selben Ausgang starten beide Ziele gleichzeitig. `"join": "all"` lässt einen Baustein auf alle eingehenden Äste warten. `start` und `end` sind feste Namen.

Die Adresse eines Workflows ist ein Baumpfad: `projects/<projekt>/review-lint`. Projektübergreifende Workflows unter `shared/…` kommen in Stufe 5; der Pfad ist schon jetzt die einzige Art, einen Workflow zu nennen.

### Die drei Bausteine der ersten Stufe

| Typ | Was er tut | Ausgänge |
| --- | --- | --- |
| `script` | Führt TypeScript oder JavaScript mit JsEval aus. Das ist der Grundstein. | frei, das Skript nennt den Port |
| `command` | Startet einen Kommandozeilen-String, ohne Skript. Ruft dasselbe C#-Modul auf wie `cli.run()`. | `pass`, `fail` |
| `wait` | Hält an, bis eine Person einen seiner Ports wählt. | frei, in `ports` genannt |

Ein Skript importiert Module, die C#-Klassen sind, und nennt am Ende Port und Ausgabe:

```ts
import * as cli from 'cli';
import * as agent from 'agent';
import * as run from 'run';

const r = await cli.Run("pnpm test --reporter=dot");
const failed = Number(/(\d+) failed/.exec(r.Stdout)?.[1] ?? 0);

async function decide() {
  if (failed === 0) return { port: "pass", output: { failed } };
  const answer = await agent.Ask(`Schlage eine Korrektur vor: ${failed} Tests rot bei "${run.Task}"`, { tier: "quick" });
  return answer.NeedsInput
    ? { port: "frage", output: { question: answer.NeedsInput } }
    : { port: "fail",  output: { failed, advice: answer.Text } };
}

export const result = await decide();
```

`agent.Ask` liefert entweder eine Antwort oder `NeedsInput` mit der Rückfrage des Agenten. So wird eine Rückfrage nicht mehr still zum Ergebnis; das Skript führt sie über einen eigenen Port zu einem `wait`-Baustein.

Die Ausgabe jedes Bausteins wird je Runde im Lauf gespeichert. Spätere Skripte lesen sie über `run.Outputs`.

### Bausteine arbeiten neben Elsa, nicht in Elsa

Jeder arbeitende Baustein startet seine Arbeit, setzt in Elsa ein Bookmark und gibt sofort zurück. Die Arbeit läuft daneben, auch wenn sie zehn Minuten dauert. Ist sie fertig, wird das Bookmark mit Port und Ausgabe fortgesetzt. Deshalb blockiert ein langes Tool weder Elsa noch einen parallelen Ast.

Die Stelle ist eine Schnittstelle. Hier würde später geteilt, falls der Ablauf einmal auf einem zentralen Server liegen soll:

```csharp
public interface IBlockRunner
{
    // Startet die Arbeit eines Bausteins oder nimmt eine laufende wieder auf. Kehrt sofort zurück.
    void Start(BlockExecution execution);   // Lauf, Baustein, Runde, Eingaben
}

public interface IBlockResults
{
    // Wird gerufen, wenn die Arbeit fertig ist: Ausgabe speichern, Elsa mit dem Port fortsetzen.
    Task Completed(BlockExecution execution, string port, JsonElement output);
    Task Failed(BlockExecution execution, string reason);
}
```

Elsa läuft im tokenbasierten Flowchart-Verfahren, der Join über die Merge-Einstellung. Beides hat der Versuch als nötig gezeigt.

### Was einen Neustart übersteht

Ein laufendes Skript lässt sich nicht speichern. Nach einem Service-Neustart beginnt es von vorn. Damit dabei nichts doppelt passiert, zeichnen Module mit Außenwirkung ihre Aufrufe auf:

| Aufruf | Vor dem Aufruf | Nach dem Neustart |
| --- | --- | --- |
| `agent.Ask` | Auftrag mit fester Kennung gespeichert | Hat er ein Ergebnis, kommt es sofort zurück. Sonst wird die Session über die Kennung wiedergefunden, keine zweite entsteht. |
| `cli.Run` | Absicht gespeichert | Hat er ein Ergebnis, kommt es sofort zurück. Fehlt es, hält der Baustein an und verlangt einen bewussten neuen Versuch, wie das Quality Gate heute. |

```csharp
public sealed class CliModule(BlockContext block) : IJsModule
{
    public Task<CliResult> Run(string command) =>
        block.Recorded("cli.run", command, () => Cli.RunAsync(block.Directory, command, block.Cancellation));
}
```

Der `command`-Baustein ruft `Cli.RunAsync` über dieselbe Aufzeichnung auf. Ein Plugin-Reload oder CodeAlta-Neustart berührt laufende Skripte gar nicht; sie warten im Service weiter.

### Die Brücke

Zwei Verträge, unabhängig vom Transport:

```csharp
// Der Service ruft das Plugin. Der Aufruf stößt den Turn nur an; die Antwort kommt mit AgentCompleted zurück.
public interface IAgentHost
{
    Task StartAgent(AgentRequest request);   // Kennung, Projekt, Titel, Prompt, Profil, Tier
}

// Das Plugin ruft den Service.
public interface IFactoryService
{
    Task Register(string instance);                      // die feste Kennung dieser CodeAlta-Instanz
    Task AgentCompleted(AgentResult result);
    Task<RunInfo> StartRun(StartRunRequest request);     // Baumpfad, Projekt, Projektordner, Auftrag
    Task<RunInfo[]> ListRuns(string project);
    Task<RunInfo> GetRun(string runId);
    Task<RunInfo> Decide(string runId, string block, string port, string? note);   // für wait-Bausteine
    Task<RunInfo> Retry(string runId, string block);
}
```

- **Zuordnung:** Jede Verbindung hat eine feste Kennung, die das Plugin über `Services.State` behält. Ein Lauf merkt sich die Verbindung, die ihn gestartet hat, und seine Agentenaufträge gehen nur dorthin. Ist sie nicht verbunden, wartet der Auftrag.
- **Absicherung:** Der Service lauscht nur auf `127.0.0.1` und schreibt beim Start Adresse und ein zufälliges Token nach `~/.alta/factory/service.json`, lesbar nur für deinen Benutzer. Das Plugin liest die Datei bei jedem Verbindungsversuch und sendet das Token mit. Aufrufe ohne Token oder mit fremdem `Origin` werden abgewiesen.
- **Beenden:** Der Service schließt seine offenen Verbindungen beim Herunterfahren selbst. Im Versuch hielt er sie 30 Sekunden offen, und das Plugin merkte so lange nichts.
- **Transport:** Cocoar.SignalARRR 6.0.0-beta.2. Schritt 2 hat gezeigt, dass sein Client im Ein-Datei-Plugin lädt. Die Verträge liegen in `plugin/factory-bridge/Contracts.cs`; das Plugin bindet die Datei mit `#:include` ein, der Service als verlinkte Quelldatei.

Bedient wird Stufe 1 über Befehle des Plugins, die auch Agenten nutzen können:

```text
alta flow start --workflow projects/codealta-factory/review-lint --stdin
alta flow list
alta flow show <run-id>
alta flow decide <run-id> --block approval --port approve
```

### Speicherung

Eine SQLite-Datei unter `~/.alta/factory/factory.db`, angesprochen über EF Core:

| Tabelle | Inhalt |
| --- | --- |
| `runs` | Lauf, Baumpfad, eingefrorene Kopie des Workflows samt Skripten, Projekt, Verbindung, Stand |
| `run_state` | der serialisierte Elsa-Zustand des Laufs |
| `outputs` | Ausgabe je Baustein und Runde |
| `calls` | aufgezeichnete Modulaufrufe mit Absicht und Ergebnis |

Ausgabe und neuer Elsa-Zustand werden in einer Transaktion geschrieben. Ausgaben stehen nicht im Elsa-Zustand, denn dort ließen sie ihn im Versuch eins zu eins wachsen.

## Schritte

- [x] 1. Projekte anlegen: `service/Factory.Service` (ASP.NET, `net10.0`, Pakete `Elsa.Workflows.Core` 3.10.3, `Cocoar.JsEval.Engine` und `Cocoar.JsEval.TypeScript` 5.0.1, `Microsoft.EntityFrameworkCore.Sqlite`) und `service/Factory.Tests` (xUnit). `dotnet test service` läuft leer durch.
- [x] 2. Transport prüfen: ein Wegwerf-Plugin mit `#:package Cocoar.SignalARRR.Client@6.0.0-beta.2` verbindet sich mit einem Hub im Service, beantwortet einen typisierten Aufruf und übersteht `alta plugin reload`. Ergebnis und gewählten Transport in dieser Datei unter „Entscheidungen“ eintragen.
- [x] 3. Workflow-Format 2: Ordner lesen, prüfen (unbekannter Typ, fehlende Skriptdatei, Ausgang ohne Verbindung, unerreichbarer Baustein) und nach Elsa übersetzen, tokenbasiert, `join` als Merge-Einstellung. Tests: Schleife, übersprungene Rückkante, Fork mit Join, aus `Program.cs` und `jseval/Program.cs` des Versuchs übernommen.
- [x] 4. Speicher mit EF Core und SQLite: die vier Tabellen, Lauf anlegen, Zustand und Ausgabe in einer Transaktion schreiben. Test: Nach jedem Schritt mit neuem Prozesszustand laden und fortsetzen.
- [x] 5. Baustein-Ausführung: `IBlockRunner` und `IBlockResults`, dazu die Bausteine `script` (TypeScript übersetzen, Module `cli`, `agent`, `run`), `command` und `wait`. Test: zwei Skripte in parallelen Ästen warten gleichzeitig, ein langes Tool blockiert den anderen Ast nicht.
- [x] 6. Aufzeichnung: `BlockContext.Recorded` mit Absicht und Ergebnis in `calls`. Tests: Neustart, während `agent.Ask` wartet (kein zweiter Auftrag). Neustart, während `cli.Run` läuft (Baustein hält an, `Retry` führt es einmal aus). Neustart nach einem fertigen `cli.Run` (wird nicht wiederholt).
- [x] 7. Wiederaufnahme beim Start des Service: Für jeden Lauf mit offenen arbeitenden Bausteinen die Ausführung neu starten.
- [x] 8. Brücke im Service: die beiden Verträge über den gewählten Transport, Token-Datei, Bindung an `127.0.0.1`, Zuordnung der Aufträge zur Verbindung des Laufs, erneutes Senden offener Aufträge beim Wiederverbinden, Schließen der Verbindungen beim Beenden. Tests gegen einen nachgebildeten `IAgentHost`: zwei Verbindungen, Auftrag geht nur an die richtige. Aufruf ohne Token wird abgewiesen.
- [x] 9. Plugin `plugin/factory-bridge/plugin.cs`: verbinden und wiederverbinden, `StartAgent` (Session über den Titel wiederfinden oder anlegen, Prompt genau einmal senden, auf das Ende des Turns warten, Antwort melden; aus `plugin/plugin.cs` des Versuchs und aus `src/Host.cs`), die Befehle `alta flow start|list|show|decide|retry`. `alta plugin build factory-bridge` ist fehlerfrei.
- [x] 10. `agent.Ask` mit Rückfrage: Der Auftrag an den Agenten verlangt entweder das Ergebnis oder eine Rückfrage in fester Form; das Modul liefert `Text` oder `NeedsInput`. Test mit beiden Antwortformen.
- [x] 11. Beispiel `demo/.alta/factory/workflows/review-lint/` wie oben, und `service/README.md`: starten, Plugin laden, Lauf starten, was wo liegt.
- [x] 12. Desktop-Test nach der Liste unten, Ergebnis in `docs/desktop-4.5.5-service.md`.

## Wie es geprüft wird

- [x] `dotnet test service` endet ohne Fehler.
- [x] Desktop: Service starten, Plugin laden. `alta flow start` mit dem Beispiel legt zwei Sessions gleichzeitig an, der Lauf erreicht `approval`, `alta flow decide … --port approve` beendet ihn. `alta flow show` zeigt die Ausgaben aller Bausteine.
- [x] Desktop: `alta plugin reload factory-bridge`, während beide Sessions arbeiten. Der Lauf endet normal, und es gibt genau zwei Sessions.
- [x] Desktop: Service beenden und neu starten, während eine Session arbeitet. Das Plugin ist nach höchstens fünf Sekunden wieder verbunden, der Lauf endet normal, keine Session ist doppelt.
- [x] Desktop: Service beenden, während `pnpm lint` (im Test ein `sleep 20`) läuft. Nach dem Neustart steht der Baustein auf „neuer Versuch nötig“, `alta flow retry` führt ihn einmal aus.
- [x] `curl http://127.0.0.1:<port>/…` ohne Token liefert 401.
- [x] Das Plugin `factory` und `git status` unter `src/`, `ui/`, `tests/` sind unverändert.

## Entscheidungen

| Entscheidung | Wahl | Grund |
| --- | --- | --- |
| Umfang dieses Plans | Stufe 1. Die Stufen 2 bis 5 je ein eigener Plan. | Die erste Stufe bleibt klein, und jede weitere baut auf dem auf, was sie zeigt. |
| Transport | SignalARRR 6.0.0-beta.2. Schritt 2 ist bestanden: Das Plugin baut mit `#:package Cocoar.SignalARRR.Client`, verbindet sich, typisierte Aufrufe gehen in beide Richtungen, und ein Reload ist sauber, wenn das Plugin seine Verbindung schließt. | Du bevorzugst SignalARRR. Sein Client bringt den SignalR-Client und einen Quellgenerator ins Plugin; beides lädt dort. |
| Ein Agenten-Turn als ein Aufruf mit Rückgabewert? | Nein: `StartAgent` stößt an, `AgentCompleted` meldet das Ergebnis. | Bricht die Verbindung, scheitern bei SignalARRR alle offenen Aufrufe sofort und sind nicht wiederholbar. Ein Turn dauert Minuten. Offene Aufträge sendet der Service nach dem Wiederverbinden erneut. |
| Wer führt Skripte und Tools aus? | Der Factory-Prozess. Das Plugin führt nur Agenten-Turns aus. | JsEval und Jint bleiben aus dem Plugin heraus. |
| Heutige Factory | Bleibt bis Stufe 4 unverändert neben dem Neuen. Das neue Plugin heißt solange `factory-bridge`, seine Befehle `alta flow`. | Kein Zeitpunkt, an dem nichts läuft. |
| Wer startet den Service? | In Stufe 1 du von Hand. In Stufe 5 startet ihn das Plugin, falls er fehlt, losgelöst von CodeAlta. | So hast du es für den ersten Schritt gewollt. |
| Datenbank | SQLite über EF Core, auch auf Dauer (am 2026-12-05 entschieden: Postgres entfällt) | Der Service läuft lokal; erst ein zentraler Service mit mehreren Schreibern bräuchte eine andere Datenbank. |
| Lange Tools | Laufen neben Elsa, Elsa wartet mit einem Bookmark. | Im Versuch so mit Skripten geprüft. |
| Wo werden Skripte bearbeitet? | Als Dateien neben `workflow.json`. Der Editor in Stufe 2 öffnet sie in CodeAltas eigenem Code-Editor, und der Service schreibt die Typdefinitionen der Module daneben. In der Review so entschieden. | Monaco steht einem Plugin-Canvas laut Plugin-Dokumentation nicht zur Verfügung. Dateien geben saubere Git-Diffs, und Agenten können sie schreiben. Ob CodeAltas Editor die Typdefinitionen für Vorschläge nutzt, ist ungeprüft. |
| Wie wird der Elsa-Zustand gespeichert? | In eigenen Tabellen, mit Elsas Kernpaket. Elsas Laufzeit mit eigener Persistenz kommt in Stufe 5. In der Review so entschieden. | Der Weg ist in den Versuchen geprüft. |
| Aufgabe `vhxn` | Bleibt offen, bis Stufe 4 `Factory.csproj` entfernt. Das neue Plugin wird mit `alta plugin build` geprüft und braucht keinen Pfad zu CodeAltas Assemblies. | Der Fehler betrifft nur den alten Build. |


## Was die Ausführung ergeben hat

- **Tests:** `dotnet test service` läuft mit 22 Tests ohne Fehler.
- **Desktop-Test:** alle sechs Prüfungen bestanden, Protokoll in `docs/desktop-4.5.5-service.md`. Nach einem Service-Neustart war das Plugin nach 2 Sekunden wieder verbunden.
- **Zusätzlich gebaut:** Beim Beenden des Service werden laufende Tools gestoppt. Im Desktop-Test lief ein `sleep 20` nach dem Ende des Service weiter und wäre neben dem neuen Versuch gelaufen.
- **Fehlermeldungen über die Brücke:** SignalARRR hält die Meldung einer Ausnahme zurück, die es nicht kennt; beim Aufrufer kam nur „The server failed to handle this call“ an. Was der Aufrufer wissen muss (fehlerhafter Workflow, unbekannter Lauf), sendet der Service deshalb als Anwendungsfehler (`HARRRException`).
- **Verträge im Namensraum:** Der Quellgenerator von SignalARRR 6.0.0-beta.2 erzeugt für einen Vertrag ohne Namensraum Code, der nicht baut. Die Verträge liegen deshalb in `Factory.Contracts`.
- **Optionen an Modulfunktionen:** Ein Parameter vom Typ `object` bekommt von JsEval den Skriptwert selbst, nicht dessen Inhalt. `agent.Ask` nimmt seine Optionen deshalb als `IDictionary<string, object?>`.
- **Schreibweise im Skript:** Modulfunktionen heißen wie in C# (`cli.Run`). Die Felder ihrer Ergebnisse lassen sich klein oder groß geschrieben lesen (`r.exitCode`, `r.ExitCode`); gespeicherte Ausgaben stehen klein geschrieben in `run.Outputs`.
- **Meldungen auf Englisch:** Fehlermeldungen des Service und die Hilfe von `alta flow` sind englisch. Die zweisprachige Oberfläche kommt mit dem Editor in Stufe 2.

## Fahrplan nach Stufe 1

| Stufe | Ergebnis | Geprüft durch |
| --- | --- | --- |
| 2 – Oberfläche | Editor für Format 2 und Laufansicht im Canvas des Plugins: Bausteine verbinden, Skript öffnen, Lauf starten, freigeben, neuen Versuch auslösen. | Ein Workflow wird im Canvas gebaut, gestartet und freigegeben, ohne einen Befehl zu tippen. |
| 3 – Agenten wie heute | Ein Agenten-Baustein mit dem, was die Factory heute kann: Profile und Modellprofile, Worktree je Lauf, Start aus Issue oder Workitem, Klärung einer Rückfrage in der Session, Abschlussbericht. | Der Workflow aus deinem Screenshot (Issue bis Merge) läuft im neuen System. |
| 4 – Ablösung | Bestehende Workflow-Dateien werden nach Format 2 umgewandelt. `src/`, `ui/`, `tests/`, `Factory.csproj` und `scripts/package.py` entfallen, das Plugin heißt wieder `factory`. Alte Läufe laufen vorher im alten Plugin zu Ende. | Jeder Workflow unter `demo/` und `examples/` läuft nach der Umwandlung. |
| 5 – Betrieb | Das Plugin startet den Service bei Bedarf. Projektübergreifende Workflows unter `shared/…`. Timer und Ereignisse über Elsas Laufzeit. | Je Punkt ein eigener Test. |

Für Stufe 4 werden die heutigen Blöcke zu fertigen Bausteinen auf dem Neuen:

| Heute | Im neuen System |
| --- | --- |
| Modell-Prompt, Analyse, Prüfagent | Agenten-Baustein |
| Planung, Umsetzung, Review mit Rundenlimit | Agenten-Bausteine in einer Schleife |
| Planfreigabe | `wait` |
| Ja/Nein-Gateway mit Agent | Agenten-Baustein mit zwei Ports |
| Ja/Nein-Gateway mit Pfadregel | `script` ohne Session |
| Quality Gate | `command` |
| Agentenpool | `script`, das seine Pakete parallel vergibt |

## Risiken

- SignalARRR 6.0.0 ist eine Beta, und sein Client zieht `Microsoft.Extensions.*` ins Plugin. Schritt 2 prüft das zuerst, der Ausweg ist erprobt.
- Ein Skript, das nach einem Neustart von vorn läuft, muss dieselben Aufrufe in derselben Reihenfolge machen. Weicht es ab, passt die Aufzeichnung nicht mehr. Der Service erkennt das am Aufruf (anderer Name oder andere Argumente an derselben Stelle) und hält den Baustein mit einer Meldung an, statt ein falsches Ergebnis zu liefern.
- Skripte und Tools laufen im Factory-Prozess mit deinen Rechten, außerhalb von CodeAltas Sandbox und Berechtigungsabfragen. Für das Quality Gate gilt das heute schon; frei geschriebene Skripte machen es breiter.
- Zwei Systeme nebeneinander bis Stufe 4. Sie teilen nur den Ordner `.alta/factory/workflows/`; Format 2 liegt in Unterordnern, Format 1 in Dateien, sie stören sich nicht.

## Nicht Teil dieses Plans

- Editor, Laufansicht und alles Weitere aus den Stufen 2 bis 5.
- Ein zentraler Server. Die Schnittstelle `IBlockRunner` hält die Stelle frei.
- Teil-Workflows, Timer und Ereignisse.
- Änderungen an Cocoar.JsEval. Die Jint-Version spielt keine Rolle mehr, weil JsEval nicht im Plugin läuft.

<details><summary>Belege</summary>

- Versuche unter `/Users/bwi/.alta/scratchpad/2026-12-04-elsa-spike-07a8cc/`: `Program.cs` (Elsa allein: Schleifen, Fork und Join, Teilablauf, Warten, Speichern vor einem Schritt, Absturzfälle, Größe des Zustands), `jseval/` (JsEval 5.0.1 mit Modulen, TypeScript, Typdefinitionen, Neustart), `service/` und `plugin/` (getrennte Prozesse, echte Sessions, Reload und Neustart). Der Ordner wird nach einer Woche ohne Änderung gelöscht: Schritt 3 und 9 übernehmen daraus, was sie brauchen.
- Tokenbasiert und Merge-Einstellung: Im voreingestellten Verfahren von Elsa 3.10.3 scheiterten im Versuch die übersprungene Rückkante und der Join; der veraltete Join-Baustein warf „Failed to evaluate activity input 'Mode'“.
- Monaco: `references/script-libraries.md` der Plugin-Dokumentation: „Monaco, CodeMirror, xterm, … are **not** plugin modules.“ Ein Canvas kann mit `alta.host.openFile(path, { line })` eine Projektdatei in CodeAltas Editor öffnen.
- SignalARRR-Client 6.0.0-beta.2: Ziele `net10.0` und `net11.0`, Abhängigkeiten `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.Extensions.DependencyInjection`, `Cocoar.SignalARRR.SourceGenerator`.
- Heutige Blocktypen: `Graph.Routes` in `src/Model.cs`. Ablage der Workflows: `src/WorkflowFiles.cs`.
- Session wiederfinden über den Titel und Prompt genau einmal senden: `Candidates`, `Create`, `Send`, `Observe` in `src/Host.cs`.

</details>
