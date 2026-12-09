---
title: "Factory-Ausbau: Betrieb, freie Trigger-Map, Shared-Workflows, PR-Quelle & Alltag"
status: in-progress
created: 2026-12-09
summary: "Gesamtplan für alles, was der CodeAlta Factory noch fehlt: Auto-Start des Service, frei konfigurierbare Tag-zu-Workflow Trigger-Map (inkl. Planen mit Rückfragen und Plan-Überarbeitung), projektübergreifende shared/-Workflows, Pull Requests als Quelle, Timer/Zeitpläne sowie Verwaltung, CI und Auslieferung."
---

# Factory-Ausbau: Betrieb, freie Trigger-Map, Shared-Workflows, PR-Quelle & Alltag

Die Factory-Engine steht: Alle 6 Bausteine (`agent`, `command`, `script`, `wait`, `flow`, `exit`), Fork, `join: all`, Loops, Worktrees, Modellprofile, Subflows, Abschlussberichte und Rückfragen an GitHub-Issues laufen und sind getestet.

Was bis zum flüssigen Alltagsbetrieb und dem Zielbild einer echten Software Factory noch fehlt, bündelt dieser Plan in **sechs unabhängig auslieferbaren Phasen** (er deckt damit auch Task `rfwn` vollständig ab):

1. **Service-Betrieb & Auto-Start** — kein manuelles `dotnet run` mehr.
2. **Freie Tag → Workflow Trigger-Map & Rückfragen beim Planen** — beliebige GitHub-Labels starten passende Workflows, handhaben Rückfragen und Plan-Iterationen sauber.
3. **Projektübergreifende Workflows (`shared/`)** — Standard-Flows und Subflows einmal pflegen, in jedem Projekt nutzen.
4. **Pull Requests als Startquelle (`--pr`) & Vorlagen** — parallele PR-Reviews und fertige Beispiel-Workflows.
5. **Timer & Zeitpläne** — periodische Workflows wie Dependency-Audits.
6. **Verwaltung, Aufräumen, CI & Auslieferung** — Workflows löschen/umbenennen, Worktrees/DB aufräumen, GitHub Actions CI und Betrieb ohne Repo-Checkout.

---

## Überblick: Wie Tag-Trigger, Rückfragen und Plan-Iteration zusammenspielen

```mermaid
stateDiagram-v2
    [*] --> create_Plan: Mensch setzt freien Tag
    create_Plan --> planning: Trigger startet feature-plan\n(entfernt create Plan)
    planning --> needs_info: Plan-Agent fragt nach
    needs_info --> planning: Antwort + needs-info weg\n(oder /factory continue)
    planning --> plan_ready: Plan mit Marker gepostet\n(planning weg, plan-ready drauf)
    plan_ready --> create_Plan: Mensch kommentiert & setzt\ncreate Plan erneut (Runde 2)
    plan_ready --> implement: Mensch gibt frei (Tag implement)
    implement --> in_review: feature-implement erkennt Plan\nund erstellt PR
    in_review --> [*]
```

### Kernregeln für das Zusammenspiel

| Regel | Begründung |
| --- | --- |
| **Freie Tag → Workflow Map pro Projekt** (`.alta/factory/triggers.json`) | Jedes Repo nutzt eigene Label-Namen (`create Plan`, `implement`, `bug`, `ai:plan`). Nichts wird fest verdrahtet — auch `questionLabel` (Standard `needs-info`) ist konfigurierbar. |
| **Trigger-Tag schon bei `onStart` entfernen** (optional Arbeits-Label wie `planning` setzen) | Verhindert Endlos-Neustarts bei `cancelled`/Fehler und ermöglicht eine **zweite Planungsrunde**, indem der Mensch nach einem Feedback-Kommentar einfach erneut `create Plan` setzt. |
| **Höchstens ein aktiver Lauf pro Issue** (workflow-übergreifend) | Verhindert, dass `implement` anläuft, solange `feature-plan` noch arbeitet oder auf `needs-info` wartet. Heute prüft `Engine.cs` nur pro `(Project, Workflow, SourceKey)`. |
| **Solange `questionLabel` sitzt, ruhen Trigger** | Kein paralleler Workflow darf dasselbe Issue anfassen, während eine Rückfrage offen ist. `questionLabel` darf nicht gleichzeitig Trigger-Label sein. |
| **Plan-Marker (`<!-- factory:plan -->`)** | Analog zu `<!-- factory:question -->`: `feature-implement` findet eindeutig den aktuellsten Plan (auch nach Überarbeitung), und `feature-plan` erkennt bei Runde 2, dass es einen bestehenden Plan überarbeitet. |

### Beispiel `.alta/factory/triggers.json` (quellen-agnostisch)

Ein Trigger ist eine allgemeine Regel (`kind`, `match`, `workflow`) — GitHub-Issues, GitHub-PRs, Zeitpläne oder spätere Tracker (Jira, Azure DevOps, Workitems) nutzen dasselbe Format. Der Trigger nennt die `RunSource`; alles Weitere passiert im Workflow selbst (oder über den abstrakten Quellen-Kanal `source`):

```json
{
  "version": 1,
  "poll": "00:02:00",
  "questionTag": "needs-info",
  "triggers": [
    {
      "id": "plan-issue",
      "kind": "github.issue",
      "tag": "create Plan",
      "workflow": "shared/feature-plan",
      "onStart": { "removeTags": ["create Plan"], "addTags": ["planning"] },
      "onFinish": { "removeTags": ["planning"], "addTags": ["plan-ready"] }
    },
    {
      "id": "implement-issue",
      "kind": "github.issue",
      "tag": "implement",
      "workflow": "shared/feature-implement",
      "onStart": { "removeTags": ["implement"] },
      "onFinish": { "addTags": ["in-review"] }
    },
    {
      "id": "bugfix",
      "kind": "github.issue",
      "tag": "bug",
      "workflow": "shared/bugfix",
      "onStart": { "removeTags": ["bug"] }
    },
    {
      "id": "weekly-audit",
      "kind": "schedule",
      "cron": "0 8 * * 1",
      "workflow": "shared/audit-deps"
    }
  ]
}
```

---

## Umsetzungsplan

### Phase 1 — Service-Betrieb & Auto-Start (Teil 1 von `rfwn`)

Ziel: `alta factory` und der Canvas verbinden sich zuverlässig ohne manuelles `dotnet run`.

- [x] **1.1 Service-Startpaket & Lokation definieren:** `scripts/install-plugin.sh` publiziert `Factory.Service` nach `$FACTORY_HOME/bin` (Override `FACTORY_SERVICE_COMMAND`, `--plugin-only` zum Überspringen).
- [x] **1.2 Auto-Start in [plugin/factory/plugin.cs](plugin/factory/plugin.cs) (`Connect`):**
  - Fehlt `service.json` oder ist der darin genannte Prozess (`ProcessId`) nicht mehr erreichbar, startet das Plugin den Service losgelöst (`nohup` → `service.log` unter Unix, `CreateNoWindow` unter Windows), sodass er Plugin-Reload und CodeAlta-Neustart überlebt.
  - Lockfile (`service.lock`) und 15-Sekunden-Cooldown verhindern Doppelstarts; `FACTORY_AUTOSTART=0` schaltet Auto-Start ab.
- [x] **1.3 Kleiner SignalARRR-6.0-beta.3-Cleanup geprüft:** `ExposeException<T>` sendet `exception.Message` (einsprachig Englisch), während `Answer(...)` in [Bridge.cs](service/Factory.Service/Bridge.cs) das zweisprachige `error.Text.ToWire()` überträgt und Tests `WorkflowException.Message` lesen — `Answer(...)` bleibt daher bewusst erhalten.
- [x] **1.4 Tests:** `AutoStartTests.cs` in `Factory.Plugin.Tests` prüft Start bei fehlender `service.json`, Erholung bei veralteter `service.json` mit toter PID und Abschaltung via `AutoStartEnabled = false`.

---

### Phase 2 — Freie Tag → Workflow Trigger-Map & Rückfragen beim Planen

Ziel: Beliebige GitHub-Labels starten zugeordnete Workflows; Rückfragen, Plan-Überarbeitung und spätere Umsetzung greifen konfliktfrei ineinander.

- [ ] **2.1 Quellen-agnostisches Trigger-Modell & Validierung (`service/Factory.Service/Triggers.cs`):**
  - Datenmodell für `.alta/factory/triggers.json`: `poll`, `questionTag` (Standard `"needs-info"`), `triggers`-Liste mit `id`, `kind` (`"github.issue"`, `"github.pr"`, `"schedule"` — offen für künftige Quellen), `tag` / `cron`, `workflow`, optional `targetBranch`, `task`, `onStart`/`onFinish` (`addTags`, `removeTags`), `enabled`.
  - Validierung: eindeutige `id`, Workflow existiert (und ist gültig), keine Überschneidung zwischen `questionTag` und Trigger-Tags, gültige `kind`/Felder.
  - Lesen/Speichern analog zu `WorkflowFiles` (mit optimistischer Versionsprüfung `Version` für den Canvas).
- [ ] **2.2 Erweiterter abstrakter Quellen-Kanal in [Contracts.cs](plugin/factory/Contracts.cs) & [Issues.cs](plugin/factory/Issues.cs):**
  - `questionTag` als Parameter statt fester Konstante `NeedsInfo` in `PostQuestion`, `ReadAnswer`, `SettleQuestion` (Fallback `"needs-info"`).
  - Neue `IFactoryClient`-Methoden (quellen-neutral im Service; das Plugin dispatcht nach `kind`):
    - `PollTrigger(string projectDirectory, TriggerProbe probe)` → liefert passende offene Quellen (`RunSource[]`) für einen Trigger-Typ (z. B. `github.issue` / `github.pr` über `gh api`).
    - `UpdateSourceTags(RunSource source, string[] add, string[] remove)`.
    - `PostSourceComment(RunSource source, string? marker, string body)` (z. B. `<!-- factory:plan run=... -->`).
  - Neues Skript-Modul `source` in [Modules.cs](service/Factory.Service/Modules.cs) (`source.Comment(body, { marker })`, `source.UpdateTags({ add, remove })`), damit Workflows selbst (ohne `gh`-Wissen!) Kommentare/Pläne posten und Tags setzen können; Aufrufe laufen idempotent über `BlockContext.Recorded` (inkl. automatischer `modules.d.ts`-Erzeugung).
- [ ] **2.3 Projekt-Registrierung & Trigger-Poller im Service:**
  - Plugin meldet beim `Register(instance)` die Projekte mit vorhandener `.alta/factory/triggers.json` (und aktualisiert bei Änderungen / Canvas-Speichern).
  - Neue SQLite-Tabelle `trigger_events` (Schema-Upgrade in [Store.cs](service/Factory.Service/Store.cs)) für Idempotenz & Nachvollziehbarkeit (welches Issue wann durch welches Label welchen Lauf gestartet hat).
  - Hintergrund-Poller (`TriggerPoller`) prüft angemeldete Projekte im konfigurierbaren Intervall (`Factory:TriggerPoll`, Standard 2 Min.).
- [ ] **2.4 Rückfrage- & Konfliktschutz in [Engine.cs](service/Factory.Service/Engine.cs) und [Modules.cs](service/Factory.Service/Modules.cs):**
  - **Ein aktiver Lauf pro Issue:** Bei issue-getriebenen Starts prüft `Engine` auf `(Project, SourceKey)` mit Status `Running`/`Blocked` unabhängig vom Workflow — kein zweiter Workflow startet auf demselben Issue, solange der erste noch läuft oder auf `needs-info` wartet.
  - Poller überspringt Issues, die aktuell `questionLabel` tragen.
  - `onStart`-Labelwechsel direkt nach erfolgreichem `Engine.Start`, `onFinish`-Labelwechsel (und optionales Posten des Plans/Berichts mit Marker `<!-- factory:plan -->`) beim Übergang nach `Finished`.
  - Prompt-Erweiterung in [Modules.cs](service/Factory.Service/Modules.cs): Hinweis auf vorhandene `factory:plan`-Kommentare (neuester gilt; für Überarbeitung auf aktuellem Stand aufsetzen).
- [ ] **2.5 Canvas-UI & CLI:**
  - Neuer Bereich **Trigger** im Canvas (`ui/canvas.js` + `i18n.js`): `questionLabel` setzen, Tag → Workflow-Regeln hinzufügen/bearbeiten/löschen (`onStart`/`onFinish`-Labels), Validierungsfehler anzeigen.
  - `alta factory triggers` (oder Anzeige in `/factory-status`) zeigt aktive überwachte Projekte und den letzten Poll-Stand.
- [ ] **2.6 Tests (`Factory.Tests` + `Factory.Plugin.Tests`):**
  - Freies Label `"create Plan"` startet `feature-plan`, entfernt `"create Plan"`, setzt `"planning"` → nach Abschluss `"plan-ready"`.
  - Rückfrage während `feature-plan`: `questionLabel` gesetzt → Poller startet währenddessen keinen anderen Workflow (auch nicht, wenn `"implement"` gesetzt wird); nach Antwort läuft `feature-plan` zu Ende.
  - Plan-Überarbeitung: Kommentar + erneutes `"create Plan"` startet Runde 2 mit altem Plan + Kommentar im Prompt.
  - Danach `"implement"` → startet `feature-implement`, erkennt neuesten `factory:plan`-Kommentar, stellt geklärte `factory:question`-Fragen nicht erneut.
  - Abbruch (`cancelled`) führt nicht zu sofortigem Neustart.
  - Konfigurierbares `questionLabel` (z. B. `"waiting-for-user"`) funktioniert durchgehend in Rückfrage + Trigger-Schutz.

---

### Phase 3 — Projektübergreifende Workflows & Subflows (`shared/` · Teil 2 von `rfwn`)

Ziel: Standard-Workflows (`bugfix`, `feature-plan`, `feature-implement`, `pr-review`, `quality-gates`) einmal zentral pflegen und in allen Projekten nutzen.

- [ ] **3.1 Adressierung & Speicherort in [Definitions.cs](service/Factory.Service/Definitions.cs):**
  - Shared-Wurzel: `$FACTORY_HOME/workflows/<name>/` (Standard `~/.alta/factory/workflows/`).
  - `WorkflowFiles.Folder` akzeptiert `projects/<projekt>/<name>` **und** `shared/<name>`.
  - `WorkflowFiles.List` liefert Projekt-Workflows und Shared-Workflows (mit `Scope`: `"project"` | `"shared"`).
- [ ] **3.2 Subflow-Auflösung in [Subflows.cs](service/Factory.Service/Subflows.cs):**
  - Ein `flow`-Baustein akzeptiert `shared/<name>` oder `<name>` (Auflösung: projektlokal zuerst → Fallback auf `shared/<name>`, sodass ein Repo z. B. `quality-gates` lokal überschreiben kann).
  - Zyklus- und Tiefenprüfung (`Depth = 5`) arbeitet über Projekt- und Shared-Grenzen hinweg.
- [ ] **3.3 CLI, Trigger-Map & Canvas:**
  - `alta factory start --workflow shared/feature-plan ...` und `triggers.json` unterstützen `shared/<name>`.
  - Canvas gruppiert im Workflow-Auswahlmenü in **Projekt** und **Geteilt (shared)** und erlaubt das Anlegen/Bearbeiten in beiden Bereichen.
- [ ] **3.4 Tests:** Start eines `shared/`-Workflows im Projektkontext (mit dessen Worktree & GitHub-Repo), Subflow-Auflösung inkl. lokalem Override und Zyklus-Erkennung über `shared/`.

---

### Phase 4 — Pull Requests als Startquelle (`--pr`) & fertige Beispiel-Workflows

Ziel: PR-Reviews erstklassig unterstützen und alle Workflows aus den Slides als direkt nutzbare Vorlagen im Repo bereitstellen.

- [ ] **4.1 Startquelle `pr` in [plugin.cs](plugin/factory/plugin.cs) und [Issues.cs](plugin/factory/Issues.cs):**
  - `alta factory start --workflow pr-review --pr <nr>` sowie PR-Auswahl im Canvas.
  - `RunSource` mit `Kind = "pr"`: liest über `gh api` Titel, Body, Labels, Kommentare, Head-/Base-Branch und geänderte Dateien.
  - Kanal-Methoden (`ReadSource`, `PostComment`, `EditLabels`, `PostQuestion`) funktionieren sowohl für Issues als auch für PRs (auf GitHub teilen PRs die Issues-API für Kommentare und Labels; zusätzlich optional `PostPrReview` für Review-Events).
  - Trigger-Map in `triggers.json` unterstützt optional `scope: "issue" | "pr" | "both"` (z. B. Label `"review"` nur auf PRs).
- [ ] **4.2 Beispiel-Workflows unter `examples/`:**
  - `examples/quality-gates/` (Subflow `build → lint → test`, Ausgänge `pass` / `fail`)
  - `examples/feature-plan/` (ohne Worktree: `analyse → plan → post-plan` mit `source.Comment` + Marker `<!-- factory:plan -->`)
  - `examples/feature-implement/` (mit Worktree: `implement ↔ review → gates → publish → wait → merge`, liest Plan aus Issue)
  - `examples/pr-review/` (Fork mit 3 parallelen Spezialisten + `join: all` `synthesize` + `wait`-Freigabe + `post-review`)
  - `examples/issue-to-merge/` optional auf Subflow `quality-gates` vereinheitlichen und `examples/triggers.json` als Muster-Map beilegen.
- [ ] **4.3 Tests:** `Factory.Plugin.Tests` für `--pr`, `ReadSource` auf PRs, PR-Label-Trigger und Validierung aller Beispiel-Workflows unter `examples/` per Unit-Test (damit Beispiele nie veralten!).

---

### Phase 5 — Timer & Zeitpläne (Teil 3 von `rfwn`)

Ziel: Workflows laufen zeitgesteuert (z. B. wöchentlicher Dependency-Audit oder regelmäßige Hygiene-Checks).

- [ ] **5.1 Entscheidung Elsa-Persistenz vs. schlanker Service-Scheduler festhalten:**
  - Prüfen, ob für unsere Cron-/Intervall-Trigger eine kleine `schedules`-Tabelle in SQLite + Cron-Auswertung (z. B. `Cronos` oder Elsa Timer) genügt, ohne die gesamte bewährte `run_state`-Tabellenlogik umzubauen.
- [ ] **5.2 `schedules`-Abschnitt in `.alta/factory/triggers.json`:**
  - Felder: `id`, `workflow`, `cron` (oder `interval`), optional `task`, `targetBranch`, `enabled`.
  - Neustart-fest: merkt `lastRunAt` / `nextRunAt` in SQLite, verhindert doppelte Ausführung und überlappende Läufe desselben Schedules.
- [ ] **5.3 Sichtbarkeit & Steuerung:**
  - Anzeige der aktiven Zeitpläne (nächster Lauf, letzter Lauf) im Canvas unter **Trigger** und via `alta factory schedules`.
- [ ] **5.4 Tests:** Zeitplan löst zur fälligen Zeit aus (mit injizierbarer `TimeProvider`-Uhr), überlebt Neustart ohne Doppelstart, überspringt bei noch aktivem Lauf.

---

### Phase 6 — Alltag, Verwaltung, CI & Auslieferung

Ziel: Das Projekt rundet sich für dauerhafte Nutzung und Weitergabe ab.

- [ ] **6.1 Workflow- & Lauf-Verwaltung im Service & Canvas:**
  - `DeleteWorkflow` und `RenameWorkflow` in [Contracts.cs](plugin/factory/Contracts.cs), [Definitions.cs](service/Factory.Service/Definitions.cs) und Canvas (inkl. Warnung, wenn ein Subflow oder Trigger noch darauf verweist).
  - Skript-Bausteine beim **Als Subflow auslagern** unterstützen (Skriptdateien in den neuen Subflow-Ordner kopieren/verschieben).
  - **Worktree-Bereinigung:** `alta factory cleanup <run-id>` (+ Button im Canvas bei beendeten/abgebrochenen Läufen) entfernt den Git-Worktree sicher (nur wenn sauber/gemergt oder nach Bestätigung); optionales Workflow-Flag `cleanupWorktree`.
  - **Lauf-Historie:** Pagination oder Limit-Parameter für `ListRuns` (statt hart `Take(50)` in [Engine.cs](service/Factory.Service/Engine.cs#L402)) und `DeleteRun` / automatische Bereinigung alter abgeschlossener Läufe nach konfigurierbarer Aufbewahrungszeit.
- [ ] **6.2 Zielversionen & Paketstand prüfen:**
  - `Factory.Service` / `Factory.Tests` auf `net11.0` angleichen (sobald gewünscht) und auf finales `Cocoar.SignalARRR 6.0.0` wechseln, sobald es released ist.
- [ ] **6.3 GitHub Actions CI (`.github/workflows/ci.yml`):**
  - Job 1: JS-Syntax- & Graph-/i18n-Tests (`node --check`, `plugin/factory/tests/*.mjs`) + `dotnet test service/Factory.Tests`.
  - Job 2 (optional/wenn CodeAlta-Tool in CI installierbar): `Factory.Plugin.Tests`.
- [ ] **6.4 Verpackung & Doku:**
  - `scripts/install.sh` (oder `dotnet tool` / Release-Artefakt), das Plugin + Service-Binary zusammen installiert.
  - [README.md](README.md) aktualisieren: Auto-Start, `triggers.json`, `shared/`, `--pr`, Zeitpläne, neue Beispiele.
  - Nach Abschluss von Phase 1, 3 und 5: Task `rfwn` abschließen (`alta task complete rfwn`).

---

## Wie es geprüft wird

- [ ] Nach jeder Phase: `./scripts/verify.sh` grün (0 Fehler, 0 neue Warnungen).
- [ ] **Phase 1:** Service stoppen → in CodeAlta `alta factory list` ausführen → Plugin startet den Service selbstständig und antwortet; `alta plugin reload factory` lässt denselben Service weiterlaufen.
- [ ] **Phase 2 (End-to-End in `factory-sandbox`):**
  - GitHub-Issue anlegen, Label `create Plan` setzen → `feature-plan` startet automatisch, entfernt `create Plan`, stellt eine Rückfrage mit `needs-info`.
  - Während `needs-info` aktiv ist, testweise `implement` setzen → darf keinen zweiten Lauf starten.
  - Rückfrage am Issue beantworten → `feature-plan` schreibt Plan mit `<!-- factory:plan -->` und setzt `plan-ready`.
  - Feedback kommentieren + erneut `create Plan` setzen → Plan v2 wird erstellt.
  - Label `implement` setzen → `feature-implement` startet im frischen Worktree, nutzt Plan v2 ohne doppelte Rückfragen und öffnet den PR.
- [ ] **Phase 3:** `shared/quality-gates` aus zwei verschiedenen Projekten heraus ausführen, einmal direkt und einmal mit projektlokalem Override.
- [ ] **Phase 4:** PR-Review-Workflow gegen echten PR in `factory-sandbox` laufen lassen (`--pr` und per Label-Trigger); automatischer Test validiert alle `examples/*/workflow.json`.
- [ ] **Phase 5:** Zeitplan mit 1-Minuten-Intervall startet genau einmal pro Takt, auch nach Service-Neustart.
- [ ] **Phase 6:** Workflow im Canvas umbenennen & löschen, Worktree per `cleanup` abräumen, CI-Run auf GitHub grün.

---

## Entscheidungen

| Thema | Wahl | Warum |
| --- | --- | --- |
| Label-Namen | Frei konfigurierbar pro Projekt in `.alta/factory/triggers.json` (inkl. `questionLabel`) | Jedes Repo hat eigene Labels (`create Plan`, `implement`, `bug`, …); feste Namen passen nie überall |
| Wann Trigger-Tag entfernen | Schon bei `onStart` (optional Arbeits-Label wie `planning` drauf, bei `onFinish` Ziel-Label wie `plan-ready`) | Vermeidet Endlos-Schleifen bei Abbruch und macht Plan-Überarbeitung durch erneutes Taggen trivial |
| Parallelität pro Issue | Höchstens **ein** aktiver Lauf pro Issue (workflow-übergreifend) | Verhindert Kommentar-, Label- und Worktree-Konflikte zwischen `feature-plan` und `feature-implement` |
| GitHub-Zugriff | Weiterhin ausschließlich über `gh` im Plugin (Polling, kein Webhook) | Service bleibt rein lokal auf `127.0.0.1`, keine offene URL, nutzt bestehende `gh`-Anmeldung |
| Shared-Workflows | `$FACTORY_HOME/workflows/<name>/` mit lokalem Projekt-Override bei Subflows | Standard-Flows einmal pflegen, projektspezifische Gates lokal überschreibbar |
| Reihenfolge | Phase 1 (Auto-Start) → Phase 2 (Trigger-Map) → Phase 3 (`shared/`) → Phase 4 (`--pr` + Beispiele) → Phase 5 (Timer) → Phase 6 (Alltag & CI) | Jede Phase liefert sofort spürbaren Nutzen und ist einzeln test- und auslieferbar |

---

## Risiken

- **GitHub-API-Rate-Limit bei vielen überwachten Projekten:** Bei 2-Minuten-Polling über `gh` und 10 Projekten sind es ~300 Requests/Stunde (GitHub erlaubt 5.000/h authentifiziert — unkritisch, aber wir sollten `ETag`/`If-None-Match` oder ein Sammel-Query pro Repo vorsehen).
- **Mehrere CodeAlta-Instanzen / Rechner auf demselben GitHub-Repo:** `onStart` entfernt den Trigger-Tag sofort; im lokalen Ein-Rechner-Betrieb reicht das + SQLite-Protokoll. Bei mehreren Rechnern auf demselben Repo bräuchte es später eine explizite Zuordnung pro Maschine.
- **Auto-Start bei Entwicklung vs. Installation:** Wenn man lokal am Service-Code arbeitet, will man manchmal bewusst eine eigene Debug-Instanz starten — `FACTORY_AUTOSTART=0` und ein vorhandener laufender Prozess auf `service.json` verhindern Konflikte.
- **Elsa-Persistenz vs. SQLite-Scheduler in Phase 5:** Ein Umbau der gesamten Engine auf Elsa-eigene DB-Tabellen wäre unverhältnismäßig riskant gegenüber unserer einfachen, getesteten `run_state`-Tabelle; deshalb zuerst schlanke `schedules`-Tabelle prüfen.

---

## Nicht enthalten

- Öffentliche GitHub-Webhooks / gehosteter Cloud-Service (die Factory bleibt lokal auf dem Rechner).
- Andere Issue-Tracker als GitHub (Azure DevOps, Jira, GitLab) — die Architektur über den Quellen-Kanal im Plugin hält die Stelle frei, umgesetzt wird hier zuerst GitHub.
- Dynamischer Fan-out über Listen (`forEach`-Baustein) — bleibt ein späterer eigener Entwurf, falls konkret gebraucht.
- Committen der lokalen Präsentation unter `artifacts/factory-overview/` (bleibt bewusst lokal beim User).

---

<details><summary>Grundlagen aus dem Code</summary>

- **Service-Start & Verbindung:** [plugin/factory/plugin.cs](plugin/factory/plugin.cs#L53-L94) liest `$FACTORY_HOME/service.json` und verbindet alle 3 Sekunden neu; [service/Factory.Service/FactoryApp.cs](service/Factory.Service/FactoryApp.cs#L65-L71) schreibt `service.json` inkl. `ProcessId` und löscht es beim Stoppen.
- **Quellen & Rückfragen:** [plugin/factory/Issues.cs](plugin/factory/Issues.cs#L15-L150) nutzt `gh api` mit fester Konstante `NeedsInfo = "needs-info"`; [plugin/factory/Contracts.cs](plugin/factory/Contracts.cs#L98-L112) definiert `IFactoryClient` (`ReadSource`, `PostQuestion`, `ReadAnswer`, `SettleQuestion`).
- **Deduplizierung:** [service/Factory.Service/Engine.cs](service/Factory.Service/Engine.cs#L68-L75) dedupliziert aktuell nach `(Project, Workflow, SourceKey)` bei `Running`/`Blocked`.
- **Workflow- & Subflow-Auflösung:** [service/Factory.Service/Definitions.cs](service/Factory.Service/Definitions.cs#L232-L238) akzeptiert nur `projects/<projekt>/<name>`; [service/Factory.Service/Subflows.cs](service/Factory.Service/Subflows.cs#L48) sucht Subflows nur im selben Ordner.
- **Startquellen:** [plugin/factory/plugin.cs](plugin/factory/plugin.cs#L320-L357) unterscheidet aktuell `text`, `workItem` und `issue` (`--kind issue`); PRs fehlen.
- **Verwaltung & Limits:** [service/Factory.Service/Engine.cs](service/Factory.Service/Engine.cs#L402) begrenzt `List` auf `Take(50)`; [plugin/factory/Contracts.cs](plugin/factory/Contracts.cs#L128-L131) hat nur `ListWorkflows`, `ReadWorkflow`, `SaveWorkflow` (kein Delete/Rename); [service/Factory.Service/Bridge.cs](service/Factory.Service/Bridge.cs#L258-L263) wickelt `WorkflowException`/`FactoryException` noch manuell in `HARRRException`.

</details>
