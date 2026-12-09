# Factory for CodeAlta

Factory baut und führt Workflows aus: aus Agenten-, Skript-, Kommando- und Warte-Bausteinen, vom Issue bis zum Merge oder für jede andere Arbeit, die sich in Schritte zerlegen lässt.

Zwei Teile arbeiten zusammen:

- Der **Factory-Service** (`service/Factory.Service`) führt die Workflows als Elsa-Workflows aus. Er läuft als eigener Prozess neben CodeAlta, einer pro Rechner.
- Das **Plugin `factory`** (`plugin/factory`) verbindet CodeAlta mit ihm: Es gibt dem Service, was CodeAlta gehört (Agenten-Sessions mit ihren Worktrees, Workitems, Issues, Pull Requests, Agenten-Profile und Modelle), und bringt den Canvas **Factory** und die Befehle `alta factory` mit.

## Dokumentation

| Leitfaden | Inhalt |
| --- | --- |
| [Workflows, Beispiele & Skript-Module](docs/workflows-and-examples.md) | Fertige Vorlagen unter `examples/`, `shared/`-Workflows mit lokalem Subflow-Override, Pull Requests als Startquelle, Modellprofile (globale Aliase), Skript-Module (`cli`, `agent`, `run`, `source`). |
| [Trigger & Zeitpläne](docs/triggers-and-schedules.md) | Aufbau von `.alta/factory/triggers.json`, quellen-agnostisches Routing, Cron/Intervall-Zeitpläne, Rückfrage- & Konfliktschutz, Plan-Iteration. |
| [Betrieb, Verwaltung & Fehlerbehebung](docs/operations.md) | Installation, Auto-Start, Umgebungsvariablen, Worktree- & Laufverwaltung, Tests/CI und typische Fehlerbilder. |

## Starten & Plugin laden

```sh
./scripts/install-plugin.sh
```

Das Skript kopiert `plugin/factory` nach `~/.alta/plugins/factory` und publiziert den **Factory-Service** nach `~/.alta/factory/bin/` (`--plugin-only` überspringt den Service). Danach in einer CodeAlta-Session `alta plugin reload factory`.

Fehlt der Service beim Verbinden, **startet das Plugin ihn selbstständig** als losgelösten Prozess (überlebt Plugin-Reloads und CodeAlta-Neustarts; Log unter `~/.alta/factory/service.log`). Mit `FACTORY_AUTOSTART=0` lässt sich das abschalten, um den Service für die Entwicklung von Hand zu starten:

```sh
dotnet run --project service/Factory.Service
```

Der Service lauscht auf `127.0.0.1:5187` und legt unter `~/.alta/factory/` an:

- `factory.db`: die Läufe, ihr Zustand, die Ausgaben der Bausteine, aufgezeichnete Aufrufe, Trigger-Historie und Modellprofile (SQLite).
- `service.json`: Adresse, Token und Prozess-ID, lesbar nur für deinen Benutzer. Aufrufe ohne das Token weist der Service ab.
- `workflows/<name>/`: projektübergreifende **Shared-Workflows** (`shared/<name>`).

`FACTORY_PORT` wählt einen anderen Port, `FACTORY_HOME` einen anderen Ordner, `FACTORY_SERVICE_COMMAND` einen eigenen Startbefehl. Der Befehl `/factory-status` zeigt den Stand.

## Workflows bauen und Läufe verfolgen

Ein Workflow ist ein Ordner im Repository (`.alta/factory/workflows/<name>/`) oder projektübergreifend unter `~/.alta/factory/workflows/<name>/` (`shared/<name>`), mit `workflow.json` und einer Datei je Skript. Beispiele unter `examples/`: [issue-to-merge](examples/issue-to-merge/README.md), [feature-plan](examples/feature-plan/workflow.json), [feature-implement](examples/feature-implement/workflow.json), [pr-review](examples/pr-review/workflow.json), [quality-gates](examples/quality-gates/workflow.json), [review-lint](examples/review-lint/workflow.json) und [triggers.json](examples/triggers.json).

Der Canvas **Factory** eines Projekts öffnet sich über die Suche (`Ctrl+P`, „Open canvas: Factory“) oder mit `alta canvas open factory`.

- **Bauen & Verwalten:** **Neuer Workflow**, Bausteine aus der Palette, dann den Ausgang eines Bausteins mit dem nächsten verbinden: ziehen, oder erst den Ausgang und dann den Eingang anklicken. Rechts stehen die Angaben des gewählten Bausteins, und ohne Auswahl die des Workflows. Workflows lassen sich im Kopf **Umbenennen** (auch zwischen lokal und `shared/`) oder **Löschen**.
- **Speichern** schreibt `workflow.json` auch dann, wenn der Workflow noch Fehler hat, und zeigt sie an. Für ein neues Skript legt der Service die Datei mit einer Vorlage an; **Skript öffnen** zeigt sie im Editor von CodeAlta.
- **Verwerfen** stellt den gespeicherten Stand wieder her.
- **Geänderte Datei:** Hat sich `workflow.json` seit dem Lesen geändert, überschreibt der Canvas sie nicht, sondern fragt: **Neu laden** oder **Überschreiben**.
- **Trigger:** Der Tab **Trigger** pflegt `.alta/factory/triggers.json` mit Live-Validierung direkt im Canvas (siehe [Trigger & Zeitpläne](docs/triggers-and-schedules.md)).
- **Starten & Aufräumen:** Auftragsquelle wählen (Freitext, ein offenes Workitem des Projekts, eine Issue- oder Pull-Request-Nummer), bei Bedarf den Zielbranch nennen, **Lauf starten**. Der Graph zeigt den Stand jedes Bausteins und ändert sich, während der Lauf arbeitet. Ein wartender Baustein bietet seine Ports als Knöpfe an, ein gescheiterter **Neuer Versuch**, ein fertiger seine Ausgabe. Bei beendeten oder abgebrochenen Läufen lassen sich der Git-Worktree (**Worktree entfernen**, nur wenn sauber) und der Lauf selbst (**Lauf löschen**) direkt im Canvas entfernen.
- **Kopieren, Ausschneiden, Einfügen:** Markierte Bausteine mit Cmd/Ctrl+C, X und V oder mit den Knöpfen in der Kopfzeile. Mit ihnen gehen die Verbindungen zwischen ihnen und ihre Anordnung. Die Zwischenablage gilt im ganzen Canvas, auch nach einem Wechsel des Workflows, so wandert ein Baustein zwischen Workflow und Subflow; ein ausgeschnittener Workflow ist vor dem Wechsel zu speichern. Eingefügte Bausteine stehen rechts neben den anderen, eine vergebene ID bekommt eine Nummer (`lint-2`). Skript-Bausteine lassen sich nur in ihren eigenen Workflow einfügen, weil ihre Datei in seinem Ordner liegt.
- **Als Subflow auslagern:** Mehrere Bausteine markieren (Shift und Rahmen, oder Cmd und Klick), einen Namen für den neuen Workflow geben und **Als Subflow auslagern**. Die Bausteine kommen in den neuen Workflow, der sofort gespeichert wird; an ihrer Stelle steht ein Subflow-Baustein, und der Workflow ist zu speichern. Was in die Bausteine führt, muss einen von ihnen erreichen, dort beginnt der Subflow. Jeder Port, über den sie hinausführen, wird ein Ausgang, und führt ein Port zu mehreren Bausteinen, je einer, mit Port und Ziel im Namen. Skript-Bausteine lassen sich noch nicht auslagern.
- **Subflows:** Ein Baustein **Subflow** führt einen anderen Workflow des Projekts aus; **Subflow öffnen** zeigt ihn im Editor, **Zurück zu …** führt zurück. In der Laufansicht steht ein Subflow im Hauptflow da, wo der dringendste seiner Bausteine steht, mit dessen Namen („running · tests“). Die Lupe am Block, oder ein Klick auf ihn, öffnet den ganzen Subflow in einer Ebene über dem Board, mit den Ständen seiner Bausteine wie im Hauptflow; die Brotkrume oben führt zurück, ✕ schließt die Ebene.
- **Agenten verfolgen:** Jeder Agenten-Schritt hat **Session öffnen**. Fragt ein Agent etwas, zeigt der Baustein die Frage, und CodeAlta meldet sie. Bei einem Lauf aus einem Issue führt **Frage in Issue #n** zum Kommentar mit der Frage (siehe [Rückfragen](#rückfragen)).
- **Abschlussbericht:** Ein beendeter Lauf zeigt, was seine Bausteine gemeldet haben, auch als Markdown zum Kopieren.

## Einen Workflow von der Kommandozeile ausführen

Aus einer Session des Projekts:

```text
alta factory start --workflow review-lint --stdin                             Auftrag über die Standardeingabe
alta factory start --workflow bugfix --work-item h474                         aus einem Workitem von CodeAlta
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
alta factory start --workflow pr-review --pr 42                               aus einem GitHub Pull Request
alta factory start --workflow shared/feature-plan --issue 12                  projektübergreifender Workflow
alta factory list
alta factory start --workflow github-issue-fix --issue 1 --project factory-sandbox   in einem anderen Projekt
alta factory list --project factory-sandbox
alta factory triggers                                                         Trigger & Zeitpläne des Projekts
alta factory show <run-id>
alta factory decide <run-id> --block approval --port approve --note "passt"
alta factory retry <run-id> --block lint
alta factory cancel <run-id>                                                  Lauf abbrechen
alta factory cleanup <run-id>                                                 Worktree eines beendeten Laufs entfernen
alta factory report <run-id>                                                  Abschlussbericht als Markdown
```

`--workflow` nimmt den Namen des Ordners, `projects/<projekt>/<name>` oder `shared/<name>`.

`start`, `list` und `triggers` gelten für das Projekt der Session. `--project` wählt ein anderes, mit seiner ID, seinem Slug oder seinem Pfad. Der Lauf startet dann dort: mit dessen Workflows, dessen `origin` und dessen Issues/PRs. Ein voller Baumpfad muss zum gewählten Projekt passen.

Ein Workitem, Issue oder Pull Request wird beim Start gelesen und mit dem Lauf gespeichert; `--stdin` ergänzt dann den Auftrag. Ein zweiter Start desselben Workflows für dieselbe Quelle liefert den Lauf, der noch unterwegs ist (ein anderer Workflow auf derselben aktiven Quelle wird abgelehnt). Ein Issue oder Pull Request gehört zum GitHub-Repository von `origin`; ohne `--target-branch` gilt bei Issues der Standardbranch des Projekts und bei Pull Requests der Base-Branch. Der Zielbranch wird von `origin` geholt, und der Lauf hält den Commit fest, auf dem er dabei steht.

## Trigger & Zeitpläne (`.alta/factory/triggers.json`)

Ein Projekt kann in `.alta/factory/triggers.json` (auch im Canvas unter **Trigger**) frei definieren, welche Tags oder Zeitpläne welchen Workflow auslösen — unabhängig vom Tracker (z. B. `github.issue`, `github.pr`, `schedule`). `questionTag` legt das Rückfrage-Label fest (Standard `needs-info`). Pro Quelle läuft immer höchstens ein aktiver Workflow gleichzeitig, und solange `questionTag` gesetzt ist, starten keine weiteren Trigger auf derselben Quelle. Vollständige Referenz in [docs/triggers-and-schedules.md](docs/triggers-and-schedules.md) und Vorlage in [examples/triggers.json](examples/triggers.json).

## Bausteine

| Typ | Angaben | Ausgänge |
| --- | --- | --- |
| `script` | `file`: eine `.ts`- oder `.js`-Datei im Ordner des Workflows; `ports`: die Ausgänge, die das Skript nennen darf | wie in `ports`. Ohne `ports` gelten die Ports seiner Verbindungen |
| `agent` | `prompt`: der Auftrag; `ports`; `profile`: ein Agenten-Prompt von CodeAlta; `modelProfile`, oder direkt `model` (`provider:modell`) oder `tier`, je mit `reasoning`; `report`; `subSessions` | wie in `ports`, sonst `next`. Der Agent wählt |
| `command` | `command`: ein Kommandozeilen-String, ausgeführt über die Shell im Worktree des Laufs, sonst im Projektordner | `pass` bei Exit-Code 0, sonst `fail` |
| `wait` | `ports`: die Ausgänge, zwischen denen eine Person wählt | wie in `ports` |
| `flow` | `flow`: der Name eines anderen Workflows des Projekts, der als Subflow läuft; `ports`: seine Ausgänge | die Ausgänge des Subflows |
| `exit` | keine; die ID ist der Name des Ausgangs | keine. Ein Subflow endet hier und geht am gleichnamigen Port seines `flow`-Bausteins weiter |

Zwei Verbindungen am selben Ausgang starten beide Ziele gleichzeitig. `"join": "all"` lässt einen Baustein auf alle eingehenden Äste warten. `start` und `end` sind feste Namen. Jeder genannte Port braucht eine Verbindung.

> [!WARNING]
> Skripte und Kommandos laufen im Prozess des Service mit deinen Benutzerrechten, außerhalb der Sandbox und der Berechtigungsabfragen von CodeAlta. Nur die Agenten arbeiten in CodeAlta-Sessions mit deren Regeln. Ein Workflow aus einem fremden Repository verdient deshalb denselben Blick wie ein fremdes Skript.

Der Workflow selbst sagt, was für alle Bausteine gilt:

| Angabe | Bedeutung |
| --- | --- |
| `displayName` | Der Name im Canvas und im Abschlussbericht. |
| `context` | Was jeder Agent vor seinem eigenen Auftrag erfährt. |
| `defaultModelProfile` | Das Modellprofil der Agenten, die keines nennen. |
| `worktree` | `true`: Jeder Lauf arbeitet in einem eigenen Git-Worktree. |
| `maxRounds` | Wie oft ein Baustein je Lauf startet, bevor der Lauf dort anhält. Standard 3, `0` für kein Limit. Ein neuer Versuch erlaubt eine weitere Runde. |
| `layout` | Die Positionen der Bausteine im Canvas, je ID als `[x, y]`. Der Service wertet es nicht aus; ohne `layout` ordnet der Canvas als Schlange an, vier Bausteine je Zeile und jede zweite Zeile von rechts nach links. |

### Subflows

Ein Workflow mit Bausteinen vom Typ `exit` lässt sich als Subflow benutzen, etwa `quality-gates` mit den Ausgängen `pass` und `fail`. Beim Start fügt der Service jeden Subflow in den Workflow ein:

- Seine Bausteine bekommen die ID des `flow`-Bausteins als Präfix: aus `build` im Baustein `gates` wird `gates.build`. Unter dieser ID stehen sie im Lauf, im Bericht und in `alta factory retry <run-id> --block gates.build`; ihre Ergebnisse lesen spätere Bausteine unter ihr.
- Eine Verbindung in den `flow`-Baustein führt dorthin, wo der Subflow beginnt. Eine Verbindung im Subflow zu einem Ausgang führt dorthin, wo der gleichnamige Port des `flow`-Bausteins hinführt.
- `worktree` und `maxRounds` bestimmt der äußere Workflow. Der `context` des Subflows steht vor den Aufträgen seiner Agenten, sein `defaultModelProfile` gilt für seine Agenten ohne eigenes Modell.
- Subflows dürfen Subflows benutzen, bis zu fünf Ebenen tief. Ein Workflow, der über Subflows auf sich selbst zurückkommt, ist ein Fehler.
- Der Lauf behält seine Definition: Eine spätere Änderung am Subflow ändert keinen Lauf, der schon begonnen hat.

Allein gestartet endet ein Subflow an seinem Ausgang wie an `end`, und der Bericht nennt den Ausgang.

### Agenten

Ein Agenten-Baustein gibt seinen Auftrag an eine Session von CodeAlta. Der Service stellt ihm den Kontext des Workflows voran und hängt an, worum es im Lauf geht: den Auftrag, die Quelle, die Basis und die letzten Ausgaben der fertigen Bausteine.

Der Agent beendet seine Antwort mit einem JSON-Block. Dessen `port` ist der Ausgang, der Rest die Ausgabe des Bausteins:

````text
Der Test zeigt das Problem, die Korrektur ist klein.
```json
{"port": "pass", "summary": "Kriterien erfüllt"}
```
````

- **Rückfrage:** Eine Antwort ohne einen solchen Block ist eine Frage an dich. Der Baustein steht dann auf `asking`, bis ein späterer Turn der Session den Block bringt. Wo du antwortest, steht unter [Rückfragen](#rückfragen).
- **Eine Session je Baustein:** Läuft ein Baustein nach einem Rücksprung erneut, geht der neue Auftrag in dieselbe Session.
- **Modellprofile:** Ein Modellprofil ist ein Name für ein Modell oder einen Tier mit Reasoning-Aufwand. Der Workflow nennt den Namen, dieser Rechner legt im Canvas unter **Modellprofile** fest, was dahinter steht. Ein Workflow mit einem unbekannten Profil zeigt das als Fehler und startet nicht.
- **Worktree:** Mit `worktree` legt die erste Agenten-Session des Laufs den Worktree an, auf dem festgehaltenen Commit des Zielbranches oder auf dem Stand des Projektordners. Alle weiteren Sessions und Kommandos des Laufs arbeiten darin. Ein Kommando vor dem ersten Agenten scheitert mit einer Meldung, die das sagt. Der Service räumt den Worktree nicht ab; der Abschlussbericht nennt seinen Pfad.
- **Abschlussbericht:** Mit `report` wird der Agent zusätzlich nach `rootCause`, `fixLocation`, `changedFiles`, `checks`, `missingPrerequisites`, `upstreamFollowUp`, `committed` und `pushed` gefragt. Der Bericht nennt außerdem jede `summary`, den Exit-Code jedes Kommandos und jede Entscheidung.

### Rückfragen

Wo eine Frage steht und woran die Antwort erkannt wird, bestimmt die Quelle des Laufs:

| Quelle | Frage | Antwort |
| --- | --- | --- |
| GitHub-Issue / Pull Request | als Kommentar an der Quelle, mit dem konfigurierten `questionTag` (Standard `needs-info`), und in der Session | Label entfernen, oder ein Kommentar mit `/factory continue` auf einer eigenen Zeile; oder in der Session |
| Workitem, Freitext | in der Session, mit einer Meldung von CodeAlta | in der Session |

- **Am Issue:** Der Kommentar beginnt mit dem unsichtbaren Marker `<!-- factory:question run=<lauf> block=<baustein> -->` und ist in der Sprache des Laufs geschrieben. Eigene Kommentare erkennt die Factory am Marker, nicht am Autor. Das Label legt GitHub an, wenn es fehlt. Das Plugin schreibt mit `gh`; fehlt es oder ist es nicht angemeldet, bleibt die Frage in der Session, und der Baustein sagt das.
- **Antwort erkennen:** Solange ein Baustein auf eine Frage am Issue wartet, liest der Service das Issue alle 3 Minuten (`Factory:QuestionPoll`, etwa als Umgebungsvariable `Factory__QuestionPoll=00:00:30`). Die Antwort sind alle Kommentare nach der Frage ohne Marker. Bei `/factory continue` entfernt die Factory das Label selbst.
- **Fortsetzen:** Derselbe Lauf geht weiter, im selben Worktree. Die Session, die gefragt hat, bekommt die Antworten als nächsten Turn. Gibt es sie nicht mehr, entsteht eine neue mit dem ganzen Auftrag, und darin stehen Frage und Antworten in den Kommentaren des Issues.
- **Antwort in der Session:** Der Lauf geht weiter wie bisher. Die Factory entfernt das Label und schreibt die Antwort als Kommentar ans Issue.
- **Was ein Agent vom Issue sieht:** Vor jedem Agenten-Baustein liest der Service das Issue neu, mit allen Kommentaren als „Autor, Zeit: Text“, und speichert es im Lauf. Ein Kommentar, der während des Laufs dazukommt, steht so im Auftrag des nächsten Agenten. Ist das Issue nicht lesbar, arbeitet der Agent mit dem gespeicherten Stand, und der Baustein sagt das. Jeder Agent eines Laufs aus einem Issue erfährt, dass frühere Fragen der Factory und ihre Antworten gelten: Ein neuer Lauf zum selben Issue fragt nicht noch einmal.
- **Nach einem Neustart** wird eine Frage nicht noch einmal gestellt, und das Nachfragen geht weiter. Eine Frage, die noch nicht am Issue steht, etwa aus einer früheren Version der Factory, stellt der Baustein beim Start einmal dorthin.

### Skripte

Ein Skript exportiert `result` mit dem Port und der Ausgabe:

```ts
import * as cli from 'cli';
import * as agent from 'agent';
import * as run from 'run';

const r = await cli.Run("pnpm test");
const answer = await agent.Ask("Fasse zusammen: " + r.stdout, { tier: "quick" });
export const result = { port: r.exitCode === 0 ? "pass" : "fail", output: { summary: answer.text } };
```

Die Module sind C#-Klassen. Ihre Funktionen heißen wie dort (`cli.Run`, `agent.Ask`); die Felder ihrer Ergebnisse lassen sich klein oder groß geschrieben lesen (`r.exitCode` oder `r.ExitCode`).

Der Agenten-Baustein ruft dieselbe Funktion auf, die ein Skript als `agent.Work` erreicht. Ein Skript nimmt sie, wenn es mehr braucht als der Baustein kann, etwa zwei Agenten nacheinander:

```ts
const r = await agent.Work("Prüfe den Arbeitsstand …", { ports: ["pass", "rework"], profile: "factory-review", modelProfile: "gründlich" });
export const result = { port: r.port, output: r.output };
```

| Modul | Inhalt |
| --- | --- |
| `cli` | `Run(command)` liefert `exitCode`, `stdout`, `stderr` |
| `agent` | `Work(prompt, { ports, profile, modelProfile, model, tier, reasoning, report, subSessions, name })` liefert `port`, `output`, `text` und `session` und wartet bei einer Rückfrage auf die Antwort in der Session. `Ask(prompt, { profile, tier })` stellt eine einzelne Frage in einer eigenen Session und liefert `text`, oder `needsInput` mit der Rückfrage |
| `run` | `Task`, `Project`, `Directory`, `Id`, `Source` (Quelle des Auftrags), `TargetBranch`, `TargetCommit`, `Worktree` und `Outputs`: die letzte Ausgabe jedes fertigen Bausteins nach seiner ID |
| `source` | `Comment(body, { marker })` kommentiert an der Quelle (optional mit `<!-- factory:<marker> -->`); `UpdateTags({ add, remove })` ändert Tags an der Quelle — tracker-unabhängig |

### Typen für Skripte

Beim Speichern schreibt der Service `.alta/factory/workflows/modules.d.ts` und `tsconfig.json`. Die Datei beschreibt die Module so, wie sie der laufende Service hat, erzeugt aus den C#-Klassen. Der Canvas zeigt denselben Text unter **Module**, solange kein Baustein gewählt ist.

## Nach einem Neustart

- **CodeAlta oder das Plugin startet neu:** Die Bausteine laufen im Service weiter. Das Plugin findet seine Sessions über ihren Titel wieder, legt keine zweite an und sendet keinen Auftrag doppelt.
- **Der Service startet neu:** Ein Baustein beginnt von vorn. Aufrufe von `agent.Work`, `agent.Ask` und `cli.Run`, die schon ein Ergebnis haben, liefern es sofort; ein Agent, der noch arbeitet oder auf deine Antwort wartet, wird weiter beobachtet. Ein `cli.Run`, das beim Ende des Service noch lief, wird nicht von selbst wiederholt: Der Baustein hält an, und ein neuer Versuch (`alta factory retry` oder der Knopf im Canvas) führt nur diesen Aufruf erneut aus.
- **Ein Skript scheitert von selbst:** Der neue Versuch beginnt den Baustein von vorn und macht alle seine Aufrufe noch einmal.

Deshalb muss ein Skript bei gleichem Stand dieselben Aufrufe in derselben Reihenfolge machen. Weicht es ab, hält der Baustein mit einer Meldung an.

## Tests

```sh
./scripts/verify.sh
```

Das Skript prüft die Skripte des Canvas (`plugin/factory/tests`) und führt `dotnet test service/Factory.slnx` aus:

- `Factory.Tests` prüft den Service gegen einen Nachbau von CodeAlta und Plugin: Engine, Bausteine, Agenten, Rückfragen, Subflows, Neustart.
- `Factory.Plugin.Tests` lädt das echte Plugin `factory` aus seinen Quellen, wie CodeAlta es lädt, und verbindet es über SignalR mit dem echten Service. Nur die `alta`-Befehle von CodeAlta und `gh` sind nachgebaut. Geprüft werden die Befehle `alta factory`, die Agenten-Sessions (anlegen, Prompt genau einmal senden, auch nach einem Reload, Rückfragen) und der Kanal über GitHub-Issues. Das Projekt baut gegen das CodeAlta, das als globales dotnet-Tool installiert ist; `CodeAltaHome` wählt ein anderes.

## License

BSD 2-Clause, the license of [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
