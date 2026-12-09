# Trigger & Zeitpläne

Mit `.alta/factory/triggers.json` startet ein Projekt Workflows automatisch — über Tags (Labels) an einer Quelle oder zeitgesteuert per Cron oder Intervall.

## Quellen-agnostisches Prinzip

Ein Trigger kennt nur das Ereignis und liefert dem Workflow eine neutrale `RunSource` (oder startet ohne Quelle bei einem Zeitplan).

- Der **Factory-Service** enthält keine GitHub-spezifische Logik. Er verwaltet Trigger-Regeln, Konfliktschutz, Zeitpläne und den Rückfrage-Zustand über abstrakte Kanalaufrufe.
- Das **Plugin `factory`** übersetzt die Kanalart (`github.issue`, `github.pr`, …) auf den konkreten Tracker — aktuell GitHub über `gh`.
- **Workflows und Skripte** bleiben tracker-neutral: Sie lesen `run.Source` und schreiben über das `source`-Modul (`source.Comment`, `source.UpdateTags`).

```mermaid
flowchart LR
  T[".alta/factory/triggers.json"] --> E["TriggerEngine (Service)"]
  E -- "PollTaggedSources(kind, tags)" --> P["Plugin-Kanal (gh)"]
  P -- "RunSource (issue / pr)" --> E
  E -- "onStart: Tags anpassen" --> P
  E -- "StartRun" --> W["Workflow"]
  W -- "source.Comment / UpdateTags" --> P
  W -- "Finished -> onFinish" --> E
```

## Aufbau von `.alta/factory/triggers.json`

Die Datei liegt im Projekt unter `.alta/factory/triggers.json` und lässt sich sowohl direkt im Editor als auch im Canvas **Factory** im Tab **Trigger** bearbeiten. Eine vollständige Vorlage steht in [examples/triggers.json](../examples/triggers.json).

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
      "workflow": "feature-plan",
      "onStart": { "removeTags": ["create Plan"], "addTags": ["planning"] },
      "onFinish": { "removeTags": ["planning"], "addTags": ["plan-ready"] }
    },
    {
      "id": "implement-issue",
      "kind": "github.issue",
      "tag": "implement",
      "workflow": "feature-implement",
      "onStart": { "removeTags": ["implement"] },
      "onFinish": { "addTags": ["in-review"] }
    },
    {
      "id": "nightly-audit",
      "kind": "schedule",
      "cron": "0 3 * * 1-5",
      "workflow": "shared/dependency-check",
      "task": "Prüfe offene Sicherheitsupdates und erstelle einen Bericht."
    }
  ]
}
```

### Kopffelder

| Feld | Standard | Bedeutung |
| --- | --- | --- |
| `version` | `1` | Formatversion, muss `1` sein. |
| `poll` | `"00:02:00"` | Dokumentiertes Poll-Intervall als `TimeSpan` (mindestens `00:00:10`). Die globale Poll-Schleife des Service steuert `Factory__TriggerPoll` (Standard `00:02:00`, siehe [Betrieb](operations.md#umgebungsvariablen)). |
| `questionTag` | `"needs-info"` | Frei wählbares Tag/Label für offene Rückfragen im Projekt. Darf **nicht** gleichzeitig als Trigger-Tag in `triggers` verwendet werden. |
| `triggers` | `[]` | Liste der Trigger-Regeln. |

### Felder einer Trigger-Regel

| Feld | Pflicht | Bedeutung |
| --- | --- | --- |
| `id` | ja | Eindeutige ID der Regel (`^[A-Za-z][A-Za-z0-9_-]*$`). |
| `kind` | ja | Auslöser-Art: `github.issue`, `github.pr` oder `schedule`. |
| `workflow` | ja | Ziel-Workflow: projektlokaler Name (`feature-plan`), `projects/<projekt>/<name>` oder projektübergreifend `shared/<name>`. |
| `tag` | bei Tag-Triggern | Tag/Label an der Quelle, das den Workflow auslöst (Groß-/Kleinschreibung wird ignoriert). |
| `cron` | bei `schedule` | 5-Feld-Cron-Ausdruck in **UTC** (entweder `cron` oder `interval`, nie beides). |
| `interval` | bei `schedule` | Zeitspanne als `TimeSpan`, mindestens `00:01:00` (z. B. `"06:00:00"` oder `"1.00:00:00"`). |
| `targetBranch` | nein | Zielbranch für Worktree-Läufe. Fehlt er bei `github.issue`/`github.pr` und einem Workflow mit `"worktree": true`, greift der Standardbranch des Projekts. |
| `task` | nein | Eigener Auftragstext. Fehlt er, erzeugt der Service einen Standardauftrag mit Verweis auf Quelle bzw. Regel-ID. |
| `onStart` | nein | Aktionen an der Quelle unmittelbar nach dem Start (`addTags`, `removeTags`). |
| `onFinish` | nein | Aktionen an der Quelle, wenn der Lauf regulär `finished` erreicht (`addTags`, `removeTags`, `commentMarker`). |
| `enabled` | nein (`true`) | Mit `false` wird die Regel vorübergehend deaktiviert, ohne sie zu löschen. |

> [!NOTE]
> Enthält `onFinish` ein `commentMarker` (z. B. `"summary"`), hängt der Service beim regulären Abschluss des Laufs automatisch den Abschlussbericht als Kommentar mit `<!-- factory:<marker> run=<run-id> -->` an die Quelle.

## Cron-Ausdrücke und Zeitpläne

Zeitpläne (`"kind": "schedule"`) wertet der Service in **UTC** aus:

```text
┌───────────── Minute (0–59)
│ ┌─────────── Stunde (0–23)
│ │ ┌───────── Tag im Monat (1–31)
│ │ │ ┌─────── Monat (1–12)
│ │ │ │ ┌───── Wochentag (0–6, Sonntag = 0 oder 7)
* * * * *
```

Unterstützte Syntax je Feld: `*`, `*/n`, Einzelwerte (`5`), Bereiche (`1-5`), Bereiche mit Schrittweite (`0-30/10`) und kommagetrennte Listen (`1,15`).

- **Kein Überlappen:** Läuft der zuletzt von dieser Regel gestartete Lauf noch (`running` oder `blocked`), überspringt die Engine die nächste Fälligkeit.
- **Nachholen nach Neustart:** War der Service offline, prüft `CronSchedule` rückblickend höchstens die letzten **7 Tage** und startet die Regel einmal, statt verpasste Läufe aufzustauen.
- **Intervall (`interval`):** Startet beim ersten Poll sofort und danach wieder, sobald seit dem letzten Start mindestens die angegebene `TimeSpan` vergangen ist.

## Schutzmechanismen & Zusammenspiel mit Rückfragen

Mehrere feste Regeln verhindern Endlosschleifen und parallele Konflikte auf demselben Issue oder Pull Request:

1. **Höchstens ein aktiver Lauf pro Quelle:** Solange für eine Quelle (`(Projekt, SourceKey)`) bereits ein Lauf `running` oder `blocked` ist, startet kein Trigger einen zweiten Lauf — unabhängig davon, ob derselbe oder ein anderer Workflow konfiguriert ist. Ein manueller Start desselben Workflows auf derselben Quelle liefert den laufenden Lauf zurück; ein anderer Workflow auf derselben Quelle wird abgelehnt.
2. **Pause bei offener Rückfrage:** Trägt eine Quelle das konfigurierte `questionTag` (Standard `needs-info`), ignoriert der Poller sie vollständig, bis die Rückfrage geklärt und das Tag entfernt ist.
3. **Trigger-Tag in `onStart` entfernen:** Entfernt eine Regel ihr Auslöser-Tag sofort in `onStart.removeTags`, startet ein abgebrochener Lauf (`cancelled`) nicht automatisch endlos neu. Gleichzeitig erlaubt genau das eine saubere **Plan-Iteration**: Feedback kommentieren, Tag `create Plan` erneut setzen → Runde 2 startet mit dem bisherigen Plan (`<!-- factory:plan ... -->`) und dem neuen Feedback.
4. **Konfliktsicheres Tag-Design:** `questionTag` darf in keiner Regel als `tag` stehen; die Validierung von `triggers.json` weist eine solche Konfiguration ab. Solange `triggers.json` Validierungsfehler hat, pausiert das Polling für dieses Projekt.

> [!TIP]
> Bewährtes Muster für zweistufige Features:
> 1. Tag `create Plan` → `feature-plan` entfernt `create Plan`, setzt `planning`, postet den Plan mit Marker `factory:plan` und tauscht am Ende auf `plan-ready`.
> 2. Bei Rückfragen setzt die Factory `needs-info`; nach deiner Antwort (Label entfernen oder `/factory continue`) läuft derselbe Plan-Lauf weiter.
> 3. Reicht der Plan noch nicht: Feedback ins Issue kommentieren und `create Plan` erneut setzen — der nächste Lauf sieht den bisherigen `factory:plan`-Kommentar und überarbeitet ihn gezielt.
> 4. Passt der Plan: Tag `implement` setzen → `feature-implement` liest den neuesten `factory:plan` sowie alle geklärten `factory:question`-Antworten und setzt um.

## Verwaltung im Canvas und per CLI

- **Canvas:** Im Canvas **Factory** öffnet der Button **Trigger** die Ansicht für `.alta/factory/triggers.json`. Dort lassen sich `questionTag`, `poll` und die einzelnen Regeln anlegen, umschalten (`enabled`), bearbeiten und mit Live-Validierung speichern. Beim Verbinden registriert das Plugin automatisch alle CodeAlta-Projekte, die eine `.alta/factory/triggers.json` besitzen.
- **CLI:** `alta factory triggers` (optional mit `--project <id|slug|pfad>`) zeigt alle konfigurierten Regeln des Projekts samt Status (`enabled`), letztem Auslösezeitpunkt (`lastTriggeredAt`) und zugehöriger `lastRunId`.
