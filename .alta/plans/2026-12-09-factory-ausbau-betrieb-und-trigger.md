---
title: "Factory-Ausbau: Betrieb, freie Trigger-Map, Shared-Workflows, PR-Quelle & Alltag"
status: done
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

- [x] **2.1 Quellen-agnostisches Trigger-Modell & Validierung (`service/Factory.Service/Triggers.cs`):**
  - `.alta/factory/triggers.json` mit `poll`, `questionTag`, `triggers`-Liste (`id`, `kind`, `tag`/`cron`/`interval`, `workflow`, `targetBranch`, `task`, `onStart`/`onFinish`, `enabled`), Validierung und optimistischer Versionsprüfung.
- [x] **2.2 Erweiterter abstrakter Quellen-Kanal in [Contracts.cs](plugin/factory/Contracts.cs) & [Issues.cs](plugin/factory/Issues.cs):**
  - Konfigurierbares `questionTag` in `PostQuestion`, `ReadAnswer`, `SettleQuestion`.
  - Quellen-neutrale Methoden `PollTaggedSources`, `UpdateSourceTags`, `PostSourceComment` auf `IFactoryClient` + neues Skript-Modul `source` (`source.Comment`, `source.UpdateTags`) in [Modules.cs](service/Factory.Service/Modules.cs).
- [x] **2.3 Projekt-Registrierung & Trigger-Poller im Service:**
  - `WatchProjects`, SQLite-Tabelle `trigger_events` (Upgrade #3 in [Store.cs](service/Factory.Service/Store.cs)) und `TriggerEngine` + periodischer Poller in [FactoryApp.cs](service/Factory.Service/FactoryApp.cs).
- [x] **2.4 Rückfrage- & Konfliktschutz in [Engine.cs](service/Factory.Service/Engine.cs) und [Modules.cs](service/Factory.Service/Modules.cs):**
  - Höchstens ein aktiver Lauf pro Quelle (workflow-übergreifend), Poller überspringt Quellen mit `questionTag`, `onStart`/`onFinish`-Tag-Übergänge, `factory:plan`-Hinweis im Agenten-Prompt.
- [x] **2.5 Canvas-UI & CLI:** `TriggersPanel` im Canvas (`ui/canvas.js` + `i18n.js`) für `questionTag` und Regeln sowie `alta factory triggers`.
- [x] **2.6 Tests (`Factory.Tests` + `Factory.Plugin.Tests`):** `TriggerTests.cs` + `IssueChannelTests.cs` decken Validierung, Rückfrage-Schutz mit eigenem `questionTag`, `source`-Modul, Übergang `create Plan → planning → plan-ready → implement`, Konfliktschutz und Cron-Schedule ab.

---

### Phase 3 — Projektübergreifende Workflows & Subflows (`shared/` · Teil 2 von `rfwn`)

Ziel: Standard-Workflows (`bugfix`, `feature-plan`, `feature-implement`, `pr-review`, `quality-gates`) einmal zentral pflegen und in allen Projekten nutzen.

- [x] **3.1 Adressierung & Speicherort in [Definitions.cs](service/Factory.Service/Definitions.cs):**
  - Shared-Wurzel: `$FACTORY_HOME/workflows/<name>/` (`FactoryCore.SharedWorkflowsRoot`).
  - `WorkflowFiles.Folder`, `FolderOf`, `AllNames`, `Save` akzeptieren `projects/<projekt>/<name>` und `shared/<name>`.
- [x] **3.2 Subflow-Auflösung in [Subflows.cs](service/Factory.Service/Subflows.cs):**
  - `flow`-Baustein akzeptiert `shared/<name>` oder `<name>` (Auflösung: projektlokal zuerst → Fallback auf `shared/<name>`, auch wenn ein `shared/`-Workflow im Projekt läuft).
  - Zyklus- und Tiefenprüfung (`Depth = 5`) trennt Projekt- und Shared-Keys sauber.
- [x] **3.3 CLI & Canvas:** `alta factory start --workflow shared/<name>` und Canvas (`workflowName` akzeptiert `shared/<name>`, `ListWorkflows` liefert Projekt + Shared).
- [x] **3.4 Tests:** `SharedWorkflowTests.cs` + `DefinitionTests.cs` prüfen Speichern, Auflisten, Ausführen, Subflow-Fallback, lokalen Override und explizites `shared/<name>`.

---

### Phase 4 — Pull Requests als Startquelle (`--pr`) & fertige Beispiel-Workflows

Ziel: PR-Reviews erstklassig unterstützen und alle Workflows aus den Slides als direkt nutzbare Vorlagen im Repo bereitstellen.

- [x] **4.1 Startquelle `pr` in [plugin.cs](plugin/factory/plugin.cs), [Issues.cs](plugin/factory/Issues.cs) & Canvas:**
  - `alta factory start --workflow pr-review --pr <nr>`, Pull-Request-Auswahl im Canvas und `kind: "github.pr"` in `triggers.json`.
  - Kanal-Methoden (`ReadSource`, `PostQuestion`, `ReadAnswer`, `SettleQuestion`, `UpdateSourceTags`, `PostSourceComment`) arbeiten für Issues und PRs.
- [x] **4.2 Beispiel-Workflows unter `examples/`:** `quality-gates`, `feature-plan`, `feature-implement`, `pr-review` und `examples/triggers.json`.
- [x] **4.3 Tests:** `ExampleWorkflowTests.cs` validiert alle Beispiel-Workflows + `examples/triggers.json`; `IssueChannelTests.cs` prüft PR-Kanal und `questionTag`.

---

### Phase 5 — Timer & Zeitpläne (Teil 3 von `rfwn`)

Ziel: Workflows laufen zeitgesteuert (z. B. wöchentlicher Dependency-Audit oder regelmäßige Hygiene-Checks).

- [x] **5.1 Schlanker SQLite-Scheduler (`CronSchedule` + `trigger_events`) in [Triggers.cs](service/Factory.Service/Triggers.cs)** statt Elsa-DB-Umbau.
- [x] **5.2 `kind: "schedule"` direkt in `.alta/factory/triggers.json`** (Cron oder `interval`, neustart-fest, überlappungsfrei).
- [x] **5.3 Sichtbarkeit im Canvas unter **Trigger** und via `alta factory triggers`.**
- [x] **5.4 Tests:** `TriggerTests.Schedule_trigger_fires_on_cron_minute_and_does_not_double_fire` mit `FakeClock`.

---

### Phase 6 — Alltag, Verwaltung, CI & Auslieferung

Ziel: Das Projekt rundet sich für dauerhafte Nutzung und Weitergabe ab.

- [x] **6.1 Workflow- & Lauf-Verwaltung im Service & Canvas:**
  - `DeleteWorkflow`, `RenameWorkflow`, `CleanupWorktree` (`alta factory cleanup <run-id>` + Button im Canvas), `DeleteRun` (Button im Canvas) inkl. Tests in `WorkflowFileTests.cs`.
- [x] **6.2 Zielversionen & Paketstand:** `Factory.Service`/`Factory.Tests` bleiben bewusst auf `net10.0` (CI-Kompatibilität) bis `SignalARRR 6.0.0` final erscheint.
- [x] **6.3 GitHub Actions CI (`.github/workflows/ci.yml`):** JS-Checks, Canvas-Tests (`graph.mjs`, `i18n.mjs`) und `dotnet test service/Factory.Tests`.
- [x] **6.4 Verpackung, Doku & `rfwn`:** `scripts/install-plugin.sh` installiert Plugin + Service-Binary; `README.md` aktualisiert; Task `rfwn` abgeschlossen.

---

## Wie es geprüft wird

- [x] `./scripts/verify.sh` grün (JS-Tests + 79 Service-Tests + 27 Plugin-Tests, 0 Fehler, 0 Warnungen).
- [x] **Live in CodeAlta:** `./scripts/install-plugin.sh` + `alta plugin reload factory` → Plugin startet `Factory.Service` selbstständig aus `~/.alta/factory/bin/Factory.Service.dll`, `alta factory list` und `alta factory triggers` antworten auf Port 5187.
- [ ] Optionale End-to-End-Übung gegen ein echtes GitHub-Repo (`factory-sandbox`) mit `triggers.json` nach Wunsch des Users.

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
