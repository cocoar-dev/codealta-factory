# Factory-Service

Der Factory-Service führt Workflows als Elsa-Workflows aus. Er läuft als eigener Prozess neben CodeAlta, einer pro Rechner. Das Plugin `factory-bridge` verbindet CodeAlta mit ihm: Es führt die Agentenaufträge des Service als Sessions aus und bringt die Befehle `alta flow` mit.

Dies ist Stufe 1 des Umbaus. Die bisherige Factory (`src/`, `ui/`, Plugin `factory`) läuft unverändert daneben.

## Starten

```sh
dotnet run --project service/Factory.Service
```

Der Service lauscht auf `127.0.0.1:5187` und legt unter `~/.alta/factory/` zwei Dateien an:

- `factory.db`: die Läufe, ihr Zustand, die Ausgaben der Bausteine und die aufgezeichneten Aufrufe (SQLite).
- `service.json`: Adresse und Token, lesbar nur für deinen Benutzer. Das Plugin liest sie bei jedem Verbindungsversuch. Aufrufe ohne das Token weist der Service ab.

`FACTORY_PORT` wählt einen anderen Port, `FACTORY_HOME` einen anderen Ordner. Das Plugin liest `FACTORY_HOME` ebenfalls.

## Plugin laden

```sh
cp -R plugin/factory-bridge ~/.alta/plugins/
```

Danach in einer CodeAlta-Session `alta plugin reload factory-bridge`. Das Plugin verbindet sich beim Laden und versucht es alle drei Sekunden neu, solange der Service nicht läuft. Der Befehl `/factory-bridge-status` zeigt den Stand.

## Einen Workflow ausführen

Ein Workflow ist ein Ordner im Repository: `.alta/factory/workflows/<name>/` mit `workflow.json` und einer Datei je Skript. Ein Beispiel liegt unter [demo/.alta/factory/workflows/review-lint](../demo/.alta/factory/workflows/review-lint/workflow.json).

Aus einer Session des Projekts:

```text
alta flow start --workflow review-lint --stdin     Auftrag über die Standardeingabe
alta flow list
alta flow show <run-id>
alta flow decide <run-id> --block approval --port approve --note "passt"
alta flow retry <run-id> --block lint
```

`--workflow` nimmt den Namen des Ordners oder den vollen Baumpfad `projects/<projekt>/<name>`.

## Bausteine

| Typ | Angaben | Ausgänge |
| --- | --- | --- |
| `script` | `file`: eine `.ts`- oder `.js`-Datei im Ordner des Workflows | frei: Das Skript nennt den Port |
| `command` | `command`: ein Kommandozeilen-String, ausgeführt im Projektordner über die Shell | `pass` bei Exit-Code 0, sonst `fail` |
| `wait` | `ports`: die Ausgänge, zwischen denen eine Person wählt | wie in `ports` |

Zwei Verbindungen am selben Ausgang starten beide Ziele gleichzeitig. `"join": "all"` lässt einen Baustein auf alle eingehenden Äste warten. `start` und `end` sind feste Namen.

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

| Modul | Inhalt |
| --- | --- |
| `cli` | `Run(command)` liefert `exitCode`, `stdout`, `stderr` |
| `agent` | `Ask(prompt, { profile, tier })` liefert `text`, oder `needsInput` mit der Rückfrage des Agenten |
| `run` | `Task`, `Project`, `Directory`, `Id` und `Outputs`: die letzte Ausgabe jedes fertigen Bausteins nach seiner ID |

## Nach einem Neustart

- **CodeAlta oder das Plugin startet neu:** Die Skripte laufen im Service weiter. Das Plugin findet seine Sessions über ihren Titel wieder und legt keine zweite an.
- **Der Service startet neu:** Ein Skript beginnt von vorn. Aufrufe von `agent.Ask` und `cli.Run`, die schon ein Ergebnis haben, liefern es sofort. Ein `cli.Run`, das beim Ende des Service noch lief, wird nicht von selbst wiederholt: Der Baustein hält an, und `alta flow retry` führt ihn bewusst erneut aus.

Deshalb muss ein Skript bei gleichem Stand dieselben Aufrufe in derselben Reihenfolge machen. Weicht es ab, hält der Baustein mit einer Meldung an.

## Tests

```sh
dotnet test service/Factory.slnx
```
