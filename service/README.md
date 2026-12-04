# Factory-Service

Der Factory-Service führt Workflows als Elsa-Workflows aus. Er läuft als eigener Prozess neben CodeAlta, einer pro Rechner. Das Plugin `factory-bridge` verbindet CodeAlta mit ihm: Es führt die Agentenaufträge des Service als Sessions aus und bringt den Canvas **Factory Flow** und die Befehle `alta flow` mit.

Die bisherige Factory (`src/`, `ui/`, Plugin `factory`) läuft unverändert daneben.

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
./scripts/install-bridge.sh
```

Das Skript kopiert `plugin/factory-bridge` nach `~/.alta/plugins/factory-bridge` und entfernt dort, was es im Repository nicht mehr gibt. Danach in einer CodeAlta-Session `alta plugin reload factory-bridge`. Das Plugin verbindet sich beim Laden und versucht es alle drei Sekunden neu, solange der Service nicht läuft. Der Befehl `/factory-bridge-status` zeigt den Stand.

## Factory Flow: Workflows bauen und Läufe verfolgen

Ein Workflow ist ein Ordner im Repository: `.alta/factory/workflows/<name>/` mit `workflow.json` und einer Datei je Skript. Ein Beispiel liegt unter [demo/.alta/factory/workflows/review-lint](../demo/.alta/factory/workflows/review-lint/workflow.json).

Der Canvas **Factory Flow** eines Projekts öffnet sich über die Suche (`Ctrl+P`, „Open canvas: Factory Flow“) oder mit `alta canvas open flow`.

- **Bauen:** **Neuer Workflow**, Bausteine aus der Palette, dann den Ausgang eines Bausteins mit dem nächsten verbinden: ziehen, oder erst den Ausgang und dann den Eingang anklicken. Rechts stehen die Angaben des gewählten Bausteins.
- **Speichern** schreibt `workflow.json` auch dann, wenn der Workflow noch Fehler hat, und zeigt sie an. Für ein neues Skript legt der Service die Datei mit einer Vorlage an; **Skript öffnen** zeigt sie im Editor von CodeAlta.
- **Verwerfen** stellt den gespeicherten Stand wieder her.
- **Geänderte Datei:** Hat sich `workflow.json` seit dem Lesen geändert, überschreibt der Canvas sie nicht, sondern fragt: **Neu laden** oder **Überschreiben**.
- **Starten:** Auftrag eingeben, **Lauf starten**. Der Graph zeigt den Stand jedes Bausteins und ändert sich, während der Lauf arbeitet. Ein wartender Baustein bietet seine Ports als Knöpfe an, ein gescheiterter **Neuer Versuch**, ein fertiger seine Ausgabe.

## Einen Workflow von der Kommandozeile ausführen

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
| `script` | `file`: eine `.ts`- oder `.js`-Datei im Ordner des Workflows; `ports`: die Ausgänge, die das Skript nennen darf | wie in `ports`. Ohne `ports` gelten die Ports seiner Verbindungen |
| `command` | `command`: ein Kommandozeilen-String, ausgeführt im Projektordner über die Shell | `pass` bei Exit-Code 0, sonst `fail` |
| `wait` | `ports`: die Ausgänge, zwischen denen eine Person wählt | wie in `ports` |

Zwei Verbindungen am selben Ausgang starten beide Ziele gleichzeitig. `"join": "all"` lässt einen Baustein auf alle eingehenden Äste warten. `start` und `end` sind feste Namen. Jeder genannte Port braucht eine Verbindung.

`layout` hält die Positionen der Bausteine im Canvas, je ID als `[x, y]`. Der Service wertet es nicht aus; ohne `layout` ordnet der Canvas die Bausteine von links nach rechts an.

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

### Typen für Skripte

Beim Speichern schreibt der Service `.alta/factory/workflows/modules.d.ts` und `tsconfig.json`. Die Datei beschreibt die Module so, wie sie der laufende Service hat, erzeugt aus den C#-Klassen. Der Canvas zeigt denselben Text unter **Module**, solange kein Baustein gewählt ist.

## Nach einem Neustart

- **CodeAlta oder das Plugin startet neu:** Die Skripte laufen im Service weiter. Das Plugin findet seine Sessions über ihren Titel wieder und legt keine zweite an.
- **Der Service startet neu:** Ein Skript beginnt von vorn. Aufrufe von `agent.Ask` und `cli.Run`, die schon ein Ergebnis haben, liefern es sofort. Ein `cli.Run`, das beim Ende des Service noch lief, wird nicht von selbst wiederholt: Der Baustein hält an, und ein neuer Versuch (`alta flow retry` oder der Knopf im Canvas) führt nur diesen Aufruf erneut aus.
- **Ein Skript scheitert von selbst:** Der neue Versuch beginnt den Baustein von vorn und macht alle seine Aufrufe noch einmal.

Deshalb muss ein Skript bei gleichem Stand dieselben Aufrufe in derselben Reihenfolge machen. Weicht es ab, hält der Baustein mit einer Meldung an.

## Tests

```sh
dotnet test service/Factory.slnx
```
