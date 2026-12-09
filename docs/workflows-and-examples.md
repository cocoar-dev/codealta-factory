# Workflows, Beispiele & Skript-Module

Dieser Leitfaden beschreibt die mitgelieferten Workflow-Vorlagen, projektübergreifende **Shared-Workflows** mit lokalem Override, Pull Requests als Startquelle sowie die Skript-Module im Detail. Die Grundlagen zu Bausteintypen und `workflow.json` stehen in der [README](../README.md#bausteine).

## Fertige Vorlagen unter `examples/`

Jeder Ordner unter `examples/` ist ein vollständiger Workflow im Format 2 und wird durch die Testsuite (`ExampleWorkflowTests`) automatisch validiert.

| Beispiel | Zweck | Worktree | Besonderheiten |
| --- | --- | --- | --- |
| [feature-plan](../examples/feature-plan/workflow.json) | Feature analysieren und Plan erstellen/überarbeiten | `false` | 2 Agenten (`analyse` → `plan`) + Skript [post-plan.ts](../examples/feature-plan/post-plan.ts), postet Plan mit Marker `factory:plan`. |
| [feature-implement](../examples/feature-implement/workflow.json) | Freigegebenen Plan umsetzen bis zum Merge | `true` | `implement` ↔ `review` ↔ Subflow `quality-gates` → `publish` → `wait` (`freigabe`) → `merge`. |
| [quality-gates](../examples/quality-gates/workflow.json) | Wiederverwendbarer Subflow für Build, Format & Tests | vom Aufrufer | 3 `command`-Bausteine (`build` → `lint` → `test`) mit den Ausgängen (`exit`) `pass` und `fail`. |
| [issue-to-merge](../examples/issue-to-merge/README.md) | Durchgängiger Bugfix-Workflow (Issue → PR → Merge) | `true` | `triage` → `implement` ↔ `review` → `lint` → `tests` → `publish` → `merge`. |
| [pr-review](../examples/pr-review/workflow.json) | Paralleles Pull-Request-Review aus 3 Blickwinkeln | `false` | [fetch-diff.ts](../examples/pr-review/fetch-diff.ts) → Fan-out (`architektur`, `security`, `tests-doku`) → Fan-in (`synthesize`, `join: "all"`) → `wait` (`freigabe`) → [post-review.ts](../examples/pr-review/post-review.ts). |
| [review-lint](../examples/review-lint/workflow.json) | Kleines Skript-Beispiel mit Fan-out/Fan-in und Freigabe | `false` | Zwei parallele Skript-Bausteine (`security.ts`, `usability.ts`) → `lint` (`join: "all"`) → `approval`. |
| [triggers.json](../examples/triggers.json) | Beispiel-Trigger-Konfiguration für alle vier Kernflows | — | Verbindet `create Plan`, `implement`, `bug` und PR-Tag `review` mit den passenden Workflows. |

### Vorlagen übernehmen

Für ein einzelnes Projekt:

```sh
mkdir -p .alta/factory/workflows
cp -r examples/feature-plan examples/feature-implement examples/quality-gates examples/pr-review .alta/factory/workflows/
cp examples/triggers.json .alta/factory/triggers.json
```

Anschließend im Canvas **Factory** öffnen, die Kommandos in `quality-gates` an den eigenen Tech-Stack anpassen (z. B. `pnpm build` / `pnpm test` statt `dotnet`) und bei Bedarf Modellprofile zuweisen.

## Projektübergreifende Workflows (`shared/`)

Workflows, die in mehreren Repositories identisch laufen sollen (z. B. `feature-plan`, `pr-review` oder ein Standard-`quality-gates`), liegen zentral auf dem Rechner unter `~/.alta/factory/workflows/<name>/` (bzw. `$FACTORY_HOME/workflows/<name>/`).

```sh
mkdir -p ~/.alta/factory/workflows
cp -r examples/feature-plan examples/feature-implement examples/quality-gates examples/pr-review ~/.alta/factory/workflows/
```

- **Adressierung:** Im CLI, im Canvas und in `triggers.json` werden sie als `shared/<name>` angesprochen, z. B.:
  ```sh
  alta factory start --workflow shared/feature-plan --issue 12
  ```
- **Im Canvas:** Shared-Workflows erscheinen neben den projektlokalen Workflows in der Auswahl (mit Präfix `shared/`) und lassen sich genauso bearbeiten, umbenennen oder löschen. Über **Umbenennen** lässt sich ein Workflow auch zwischen lokal (`foo`) und geteilt (`shared/foo`) verschieben.

### Subflow-Auflösung und lokaler Override

Verweist ein `flow`-Baustein auf einen Subflow, löst der Service den Namen nach einer festen Reihenfolge auf:

| Referenz im `flow`-Baustein | Suchreihenfolge | Einsatz |
| --- | --- | --- |
| `"flow": "shared/quality-gates"` | immer `$FACTORY_HOME/workflows/quality-gates/` | Verbindlicher gemeinsamer Subflow ohne lokalen Override. |
| `"flow": "quality-gates"` | 1. `<projekt>/.alta/factory/workflows/quality-gates/`<br>2. Fallback: `$FACTORY_HOME/workflows/quality-gates/` | **Empfohlenes Muster:** Ein gemeinsamer Hauptworkflow (`shared/feature-implement`) nutzt `"flow": "quality-gates"`. Projekte ohne eigene Datei erhalten automatisch `shared/quality-gates`; ein Repo mit anderem Stack (z. B. Node oder Rust) legt nur sein eigenes `.alta/factory/workflows/quality-gates/workflow.json` an und überschreibt damit ausschließlich die Prüfschritte. |

Alle übrigen Subflow-Regeln gelten identisch für lokale und geteilte Subflows: bis zu 5 Ebenen tief, keine Zyklen, Präfix `<flow-block-id>.<inner-block-id>`, und laufende Läufe behalten den beim Start aufgelösten Stand.

## Pull Requests als Startquelle

Neben Freitext, CodeAlta-Workitems und GitHub-Issues unterstützt Factory GitHub Pull Requests als vollwertige Startquelle (`source.kind === "pr"`):

- **CLI:**
  ```sh
  alta factory start --workflow pr-review --pr 42
  alta factory start --workflow shared/pr-review --pr 42 --project mein-projekt
  ```
- **Canvas:** Im Start-Panel Quelle **Pull Request** wählen und die PR-Nummer angeben.
- **Trigger:** In `.alta/factory/triggers.json` über `"kind": "github.pr"` und ein gewünschtes Tag (z. B. `"tag": "review"`).

Beim Start liest das Plugin den PR über `gh api repos/<owner>/<repo>/pulls/<nr>` und seine Kommentare ein, ergänzt `Branch: <head> -> <base>` im Beschreibungstext und setzt ohne explizites `--target-branch` automatisch den Base-Branch des PRs. Rückfragen und Antworten funktionieren wie bei Issues — direkt in den PR-Kommentaren über `questionTag` oder `/factory continue`.

## Modellprofile (globale Modell-Aliase)

Statt konkrete Modellnamen fest in jeden Baustein zu schreiben, nutzt Factory **Modellprofile** — frei benannte Aliase, die zentral auf dem Rechner in `~/.alta/factory/factory.db` liegen und im Canvas **Factory** unter **Modellprofile** gepflegt werden.

- **Aufbau eines Profils:** Ein Name (z. B. `planer`, `implementer`, `reviewer`, `schnell`) verweist auf **entweder** ein konkretes Modell (`provider:modell`) **oder** einen CodeAlta-**Tier** (`quick`, `standard`, `complex`), jeweils optional mit `reasoning` (`minimal`, `none`, `low`, `medium`, `high`, `xhigh`, `max`).
- **Zentraler Modellwechsel:** Fällt ein Modell weg oder erscheint ein besseres, änderst du einmal das Modellprofil im Canvas — alle Workflows und Bausteine, die diesen Namen referenzieren, laufen sofort mit dem neuen Modell, ohne eine `workflow.json` anzufassen.
- **Tier-Fallback:** Zeigt ein Profil (oder ein Baustein) auf einen CodeAlta-Tier, schaltet CodeAlta bei Quota-Limit oder Provider-Ausfall automatisch auf das nächste Modell im Tier um.
- **Portabilität & Validierung:** Da `workflow.json` nur den Alias-Namen enthält, bleibt der Workflow zwischen Rechnern und Teammitgliedern portabel. Existiert ein referenziertes Profil auf einem Rechner nicht, meldet die Validierung das sofort als Fehler und der Lauf startet nicht.

### Vorrang-Reihenfolge pro Agenten-Baustein

Pro `agent`-Baustein darf immer nur **eine** Auswahl gesetzt sein (`modelProfile`, `tier` oder `model`). Beim Start löst der Service das Modell in dieser Reihenfolge auf:

1. **Direkt am Baustein:** `model` (`provider:modell`) oder `tier` (`quick` / `standard` / `complex`), optional mit `reasoning`.
2. **Alias am Baustein:** `modelProfile` (z. B. `"modelProfile": "reviewer"`).
3. **Workflow-Standard:** `defaultModelProfile` am Workflow (bei Subflows gilt das `defaultModelProfile` des Subflows für dessen eigene Agenten).
4. **Standard von CodeAlta:** Ist nichts gesetzt, startet die Session mit dem Standardmodell von CodeAlta.

Dieselben Optionen gelten in Skripten bei `agent.Work(prompt, { modelProfile, model, tier, reasoning, … })`.

## Skript-Module im Detail

Skript-Bausteine laufen als TypeScript oder JavaScript im Factory-Service und exportieren `result`:

```ts
export const result = { port: 'next', output: { summary: 'Fertig' } };
```

Die aktuelle Typdefinition erzeugt der Service beim Speichern automatisch in `.alta/factory/workflows/modules.d.ts` (und zeigt sie im Canvas unter **Module**).

### `cli`

- `cli.Run(command: string): Promise<{ exitCode, stdout, stderr }>`
- Führt den Befehl über die System-Shell (`/bin/sh -c` bzw. `cmd.exe /c`) im Worktree des Laufs aus — existiert keiner, im Projektordner.
- `stdout` und `stderr` behalten maximal die letzten 256 KiB (Tail), damit lange Logs die SQLite-Datenbank nicht aufblähen.
- Aufgezeichnet: Nach einem Neustart des Service wird ein bereits abgeschlossenes `cli.Run` nicht wiederholt; ein beim Absturz noch laufendes hält an und wartet auf `retry`.

### `agent`

- `agent.Work(prompt, options?)`: Startet oder setzt eine Agenten-Session fort, wertet den abschließenden JSON-Block aus und wartet bei einer Rückfrage auf die Antwort (in der Session oder an der Quelle).
  - `options`: `{ ports?, profile?, modelProfile?, model?, tier?, reasoning?, report?, subSessions?, name? }`
  - Aufrufe mit demselben `name` sprechen dieselbe Session an.
  - Rückgabe: `{ port, output, text, session }`
- `agent.Ask(prompt, options?)`: Stellt eine einzelne Frage in einer eigenen Session ohne Port-Vertrag.
  - `options`: `{ profile?, tier? }` (`tier`: `"quick" | "standard" | "complex"`)
  - Rückgabe: `{ text, needsInput }`

### `run`

Schreibgeschützter Zugriff auf den Kontext des aktuellen Laufs:

| Eigenschaft | Inhalt |
| --- | --- |
| `run.Id` | ID des Laufs. |
| `run.Task` | Auftragstext des Laufs. |
| `run.Project` | Projekt-ID in CodeAlta. |
| `run.Directory` | Absoluter Pfad zum Projektordner. |
| `run.Worktree` | Pfad zum Worktree des Laufs oder `null`. |
| `run.TargetBranch` / `run.TargetCommit` | Zielbranch und beim Start festgehaltener Commit, oder `null`. |
| `run.Source` | `{ kind, id, title, url, body, labels, comments }` (`kind`: `"text" \| "workItem" \| "issue" \| "pr"`), oder `null`. |
| `run.Outputs` | Letzte Ausgabe jedes bereits abgeschlossenen Bausteins nach seiner Block-ID (bei Subflows mit Präfix, z. B. `run.Outputs["gates.test"]`). |

### `source` (tracker-unabhängige Quellenaktionen)

Mit `source` kommentieren oder taggen Skripte die Quelle des Laufs, ohne zu wissen, ob dahinter ein GitHub-Issue, ein Pull Request oder ein künftiger Tracker steckt:

```ts
import * as run from 'run';
import * as source from 'source';

const plan = run.Outputs.plan?.plan ?? run.Outputs.plan?.summary ?? '';
const commentUrl = await source.Comment(plan, { marker: 'plan' });
await source.UpdateTags({ add: ['plan-ready'], remove: ['planning'] });

export const result = {
  port: 'next',
  output: { summary: commentUrl ? `Plan gepostet: ${commentUrl}` : 'Kein Quellen-Kanal' }
};
```

- `source.Comment(body, { marker? })`: Schreibt einen Kommentar an die Quelle. Mit `marker` (z. B. `'plan'` oder `'review'`) setzt der Service den unsichtbaren HTML-Kommentar `<!-- factory:<marker> run=<run-id> -->` voran. Gibt die Kommentar-URL zurück oder `null`, wenn der Lauf keine kanalgebundene Quelle hat (z. B. Freitext/Workitem).
- `source.UpdateTags({ add?, remove? })`: Fügt Tags hinzu und/oder entfernt Tags an der Quelle. Gibt `true` zurück, wenn die Änderung angewendet wurde, sonst `false`.
- Beide Aufrufe werden wie `cli.Run` in der Datenbank aufgezeichnet, sodass sie nach einem Neustart des Service nicht doppelt ausgeführt werden.

> [!WARNING]
> **Rechtegrenze:** `cli`-Kommandos und Skripte laufen im Prozess des Factory-Service mit deinen Benutzerrechten — außerhalb der CodeAlta-Sandbox. Nur `agent`-Aufrufe laufen in CodeAlta-Sessions mit deren Berechtigungen. Prüfe Workflows aus fremden Repositories vor dem Start.
