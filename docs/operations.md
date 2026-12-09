# Betrieb, Verwaltung & Fehlerbehebung

Diese Seite fasst Installation, Auto-Start, Konfigurationsvariablen, Alltagsverwaltung, Entwicklung und typische Fehlerbilder des Factory-Service zusammen.

## Installation & Update

```sh
./scripts/install-plugin.sh
```

Das Skript erledigt zwei Schritte:

1. Es synchronisiert `plugin/factory/` nach `~/.alta/plugins/factory/` (ohne `tests/`, Zielverzeichnis anpassbar über `ALTA_PLUGINS`).
2. Es publiziert `service/Factory.Service` im Release-Modus nach `~/.alta/factory/bin/` (Zielbasis anpassbar über `FACTORY_HOME`). Mit `./scripts/install-plugin.sh --plugin-only` wird nur das Plugin kopiert.

Danach in einer CodeAlta-Session das Plugin neu laden:

```sh
alta plugin reload factory
```

Den Verbindungsstatus prüft der Prompt-Befehl `/factory-status` in CodeAlta.

## Auto-Start des Factory-Service

Es läuft immer **ein** Factory-Service pro Rechner (`127.0.0.1:5187`). Sobald das Plugin geladen ist und keine aktive Instanz erreicht (`service.json` fehlt oder der dort vermerkte Prozess lebt nicht mehr), startet es den Service selbstständig als losgelösten Hintergrundprozess (`nohup` unter macOS/Linux, ohne Fenster unter Windows). Der Service überlebt Plugin-Reloads und Neustarts von CodeAlta.

### Suchreihenfolge beim Auto-Start

1. `FACTORY_SERVICE_COMMAND` (falls gesetzt — wird über `/bin/sh -c` bzw. `cmd.exe /c` gestartet)
2. `dotnet ~/.alta/factory/bin/Factory.Service.dll` (Standard nach `./scripts/install-plugin.sh`)
3. Natives Binary `~/.alta/factory/bin/Factory.Service` (bzw. `.exe` unter Windows)
4. Entwicklungs-Fallback `dotnet run --project service/Factory.Service/Factory.Service.csproj`, wenn das Plugin direkt aus dem Repository geladen wurde

### Sperre & Schutz gegen Startschleifen

- Eine Lock-Datei (`~/.alta/factory/service.lock`) verhindert, dass mehrere parallele CodeAlta-Instanzen den Service gleichzeitig starten.
- Zwischen zwei Startversuchen gilt eine Abkühlzeit von **15 Sekunden**.
- Die Standard- und Fehlerausgabe landet in `~/.alta/factory/service.log`.
- Zum manuellen Betrieb (z. B. beim Entwickeln am Service) lässt sich der Auto-Start per `FACTORY_AUTOSTART=0` abschalten:
  ```sh
  FACTORY_AUTOSTART=0
  dotnet run --project service/Factory.Service
  ```

## Dateien unter `~/.alta/factory/`

| Pfad | Inhalt |
| --- | --- |
| `bin/` | Publizierter Factory-Service für den Auto-Start. |
| `factory.db` | SQLite-Datenbank: Läufe, Bausteinzustände, Ausgaben, aufgezeichnete Skript-/Agenten-Aufrufe, Modellprofile und `trigger_events`. Schema-Upgrades laufen beim Start automatisch. |
| `service.json` | Adresse (`url`), zufälliges 32-Byte-Bearer-Token (`token`) und Prozess-ID (`processId`), auf Unix mit Dateimodus `0600` (nur eigener Benutzer). Anfragen mit `Origin`-Header (Browser) weist der Service ab. |
| `service.lock` | Interprozess-Sperre während des Auto-Starts. |
| `service.log` | Logausgabe des automatisch gestarteten Service. |
| `workflows/<name>/` | Projektübergreifende Shared-Workflows (`shared/<name>`). |

## Umgebungsvariablen

| Variable | Standard | Gilt für | Bedeutung |
| --- | --- | --- | --- |
| `FACTORY_HOME` | `~/.alta/factory` | Service & Plugin | Basisordner für `factory.db`, `service.json`, `bin/`, `workflows/`. |
| `FACTORY_PORT` | `5187` | Service | Lokaler Port auf `127.0.0.1` (`0` lässt das Betriebssystem einen Port wählen). |
| `FACTORY_AUTOSTART` | aktiv (`1`) | Plugin | Mit `0` wird der automatische Service-Start abgeschaltet. |
| `FACTORY_SERVICE_COMMAND` | — | Plugin | Eigener Startbefehl für den Auto-Start (überschreibt die Suchreihenfolge). |
| `Factory__QuestionPoll` | `00:03:00` | Service | Poll-Intervall für offene Rückfragen an Issues und Pull Requests. |
| `Factory__TriggerPoll` | `00:02:00` | Service | Poll-Intervall für Tag-Trigger und Zeitpläne. |
| `ALTA_PLUGINS` | `~/.alta/plugins` | `install-plugin.sh` | Zielordner für das Plugin. |
| `CodeAltaHome` | installiertes Global-Tool | `Factory.Plugin.Tests` | Abweichender Pfad zu einer lokalen CodeAlta-Installation beim Testen. |

## Verwaltung im Alltag

### Workflows umbenennen und löschen

- Im Canvas **Factory** stehen im Editor-Kopf **Umbenennen** und **Löschen** zur Verfügung.
- Beim Umbenennen kann ein Workflow auch zwischen projektlokal (`mein-flow`) und projektübergreifend (`shared/mein-flow`) verschoben werden.
- Bereits gestartete Läufe speichern ihre aufgelöste Definition in `factory.db` und laufen auch nach dem Umbenennen oder Löschen weiter.

### Läufe abbrechen, Worktrees bereinigen, Läufe löschen

- **Lauf abbrechen:** `alta factory cancel <run-id>` (oder im Canvas **Abbrechen**). Laufende Kommandos werden beendet, neue Bausteine starten nicht mehr. Bestehende Agenten-Sessions und der Git-Worktree bleiben erhalten, damit begonnene Arbeit nicht verloren geht.
- **Worktree bereinigen:** `alta factory cleanup <run-id>` (oder im Canvas **Worktree entfernen**). Entfernt den Git-Worktree mit `git worktree remove` (bewusst **ohne** `--force`). Funktioniert nur, wenn der Lauf `finished` oder `cancelled` ist **und** der Worktree keine uncommitteten Änderungen enthält.
- **Lauf löschen:** Im Canvas über **Lauf löschen** bei beendeten oder abgebrochenen Läufen. Entfernt den Lauf samt Block-Historie, aufgezeichneten Aufrufen und Trigger-Ereignissen aus `factory.db` (ein aktiver Lauf muss vorher abgebrochen werden).

## Neustart- und Wiederaufnahmeverhalten

| Ereignis | Verhalten |
| --- | --- |
| **Plugin-Reload / CodeAlta-Neustart** | Der Service läuft weiter. Beim Neuverbinden findet das Plugin laufende Agenten-Sessions über ihren Titel wieder und sendet keinen Auftrag doppelt. |
| **Service-Neustart** | Aktive Läufe werden beim Start automatisch wiederaufgenommen (`ResumeAll`). Bereits abgeschlossene `agent.Work`-, `agent.Ask`- und `cli.Run`-Aufrufe liefern ihr gespeichertes Ergebnis sofort. Ein Agent, der noch arbeitet oder auf eine Rückfrage wartet, wird weiter beobachtet. |
| **Unterbrochenes `cli.Run` beim Service-Neustart** | Wird nicht blind wiederholt: Der Baustein hält an; `alta factory retry <run-id> --block <id>` (oder **Neuer Versuch** im Canvas) führt nur diesen Aufruf erneut aus. |
| **Laufender Trigger-Lauf / Zeitplan** | Die `trigger_events`-Tabelle verhindert doppelte Starts; offene Rückfragen (`factory:question`) werden nach einem Neustart nicht ein zweites Mal gepostet. |

## Entwicklung, Tests & CI

Alle Prüfungen lokal ausführen:

```sh
./scripts/verify.sh
```

Das Skript prüft:

1. Syntax aller Canvas-Module (`node --check plugin/factory/ui/*.js`)
2. Canvas-Unit-Tests (`plugin/factory/tests/*.mjs`, u. a. `graph.mjs` und `i18n.mjs`)
3. Service- und Plugin-Integrationstests (`dotnet test service/Factory.slnx`: `Factory.Tests` + `Factory.Plugin.Tests`)

In GitHub Actions läuft [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) bei jedem Push auf `main` und bei Pull Requests (Canvas-Checks + `Factory.Tests` im Release-Build). `Factory.Plugin.Tests` benötigt das installierte `codealta`-Tool und läuft lokal (bzw. mit `CodeAltaHome`).

## Häufige Fehlerbilder

| Symptom | Ursache & Lösung |
| --- | --- |
| `/factory-status` zeigt „nicht verbunden“ | `~/.alta/factory/service.log` prüfen. Prüfen, ob `dotnet` im `PATH` liegt und `./scripts/install-plugin.sh` (ohne `--plugin-only`) ausgeführt wurde. Bei `FACTORY_AUTOSTART=0` den Service von Hand starten. |
| `service.json` verweist auf toten Prozess | Beim nächsten Verbindungsversuch löscht der Auto-Start eine verwaiste `service.json` automatisch (Prüfung per `processId`). Bei manuellem Start ohne Auto-Start `rm ~/.alta/factory/service.json`. |
| Port `5187` bereits belegt | Andere Instanz läuft bereits oder Port belegt: anderen Port via `FACTORY_PORT` setzen oder laufenden Prozess über die PID in `service.json` beenden. |
| Rückfragen oder Trigger auf GitHub funktionieren nicht | `gh auth status` prüfen — das Plugin nutzt `gh` für Issues, Pull Requests, Kommentare und Labels. Zudem muss `git remote get-url origin` des Projekts auf das GitHub-Repository zeigen. |
| Trigger feuern nicht, obwohl `triggers.json` existiert | `alta factory triggers` oder im Canvas den Tab **Trigger** öffnen und Validierungsfehler prüfen (z. B. fehlender Ziel-Workflow, `questionTag` als Trigger-Tag, ungültiges Cron-Format). Prüfen, ob für dieselbe Quelle bereits ein aktiver Lauf existiert oder `questionTag` gesetzt ist. |
| `alta factory cleanup` lehnt ab | Der Lauf ist noch aktiv (erst beenden oder abbrechen) oder im Worktree liegen noch uncommittete Änderungen. Änderungen im Worktree committen/verwerfen, dann erneut bereinigen. |
| `Factory.Plugin.Tests` findet CodeAlta nicht | Globales `codealta`-Tool installieren oder `CodeAltaHome=/pfad/zu/codealta dotnet test service/Factory.slnx` angeben. |
