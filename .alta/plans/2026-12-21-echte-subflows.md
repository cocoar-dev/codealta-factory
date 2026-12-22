---
title: Subflows als einen gekapselten Schritt ausführen
status: done
created: 2026-12-21
summary: Der bestehende flow-Baustein erhält einen eigenen Aufruf mit Datenvertrag, Laufzeit, Lock und Retry. Der Parent sieht ein Ergebnis, die Factory behält die internen Schritte für Diagnose, Wiederanlauf und sichere Merges.
---

# Subflows als einen gekapselten Schritt ausführen

Wer `quality-gates` aufruft, sieht im Parent **einen Schritt `gates`** – unabhängig davon, ob darin zwei oder zwanzig Prüfungen laufen. Ein Klick öffnet genau diesen Aufruf mit seinen eigenen Schritten und Versuchen. Eine zusätzliche Prüfung im Subflow erfordert keine Änderung am Parent, solange der Vertrag gleich bleibt.

Im Parent sieht das zum Beispiel so aus:

```text
gates · Quality Gates    abgeschlossen · pass · 42 s · 0,00 USD    [Aufruf öffnen]
```

**Für die Freigabe wichtig:** Der Vorschlag verlangt eine bestätigte Migration für alte Dateien mit `flow`. Ein gesetzter Lock bleibt auch bei menschlichen Rückfragen erhalten. Ein Retry des Aufrufs beginnt von vorn, aber wiederholt keine Außenwirkung stillschweigend.

## Was sich ändert

### Ein Vertrag anstelle interner Blocknamen

Der bestehende Typ `flow` bleibt. Der aufgerufene Workflow deklariert seine Eingaben mit den vorhandenen `inputs`. Der Aufrufer belegt sie über `arguments`. Jeder `exit` definiert in `returns`, welche benannten Werte er an seinem Port veröffentlicht. Beispiel für Format 4, jeweils ein Ausschnitt:

```json
{
  "id": "gates", "type": "flow", "flow": "quality-gates",
  "arguments": { "suite": "{input.testSuite}" },
  "ports": ["pass", "fail"], "lock": "integration-main", "timeout": "00:20:00"
}
```

```json
{
  "inputs": [{ "name": "suite", "required": true }],
  "blocks": [
    { "id": "pass", "type": "exit", "returns": { "summary": "{checks.summary}" } },
    { "id": "fail", "type": "exit", "returns": { "summary": "{checks.summary}", "details": "{checks.checks}" } }
  ]
}
```

Auf `fail` sieht der Parent `gates`, Port `fail`, und nur `summary` und `details`. `{gates.summary}` ist gültig, `{gates.checks.summary}` und `reads: ["gates.checks"]` nicht. `reads: ["gates"]` liefert nur das öffentliche Ergebnis. Ohne `returns` kommt `{}` zurück. Der reservierte Port `error` ist kein fachlicher Exit.

`arguments` nutzt die vorhandenen Textwerte, Platzhalter, Vorgaben und Prüfregeln. Werte beim Eintritt einmal auflösen und speichern. In `returns` bleibt ein einzelner Feldverweis ein JSON-Wert, etwa eine Liste; zusammengesetzter Text bleibt Text. Unbekannte oder fehlende Pflichtwerte sind Fehler, keine leeren Erfolge. Statisch erkennbare Fehler meldet `check`, tatsächlich fehlende Ausgaben der betreffende Aufruf.

Der Subflow behält den gemeinsamen Auftrag, die Quelle mit ihren Zugriffsregeln, Zielrevision und Arbeitsverzeichnisse. Keine automatischen Parent-Inputs, Zwischenergebnisse oder internen Agentendialoge über die Grenze – auch nicht über `run.Outputs`, `INPUT_*`, Platzhalter, `{report}`, Trigger oder Folgeprompts. Das ist eine Datenregel, keine Sandbox gegenüber dem gemeinsamen Dateisystem.

### Ein Run, ein Worktree, eigener Zustand pro Aufruf

`Subflows.Expand/Insert` entfernt heute den `flow`-Block. Stattdessen löst `WorkflowFiles.Load` die referenzierten Definitionen samt Skripten und Presets rekursiv auf und friert sie beim Run-Start ein. Lokaler Vorrang, `shared/`, Zyklusprüfung und Tiefenlimit bleiben. Kein Nachladen aktueller Dateien bei Retry oder Wiederanlauf.

Der Parent bleibt im bestehenden `FlowRunner` am `flow`-Bookmark stehen. Das Kind nutzt denselben Runner mit eigenem Elsa-Zustand und lokalen Block-IDs. Kein zweiter öffentlicher Run, kein zweiter Worker, kein neuer Worktree.

```mermaid
flowchart LR
  P[Parent erreicht gates] --> L[Lock erwerben]
  L --> K[Aufruf starten oder wiederherstellen]
  K --> W{Ergebnis}
  W -->|Frage oder Entscheidung| H[Im Aufruf warten]
  H --> K
  W -->|Eindeutiger Exit| E[Ausgaben und Parent-Fortschritt atomar speichern]
  E --> F[Lock freigeben und Parent fortsetzen]
  W -->|Fehler oder Timeout| S[Arbeit stoppen und Ende prüfen]
  S -->|bestätigt| B[Lock frei: error oder blockiert]
  S -->|unklar| U[Gesperrt zur Klärung]
```

In `Store.cs` eine Aufruftabelle mit stabiler ID, Root-Run, Elternaufruf, Block, Runde, Versuch, gebundenen Inputs, Zustand, Zeiten, Lock und Frist ergänzen. `outputs`, Ereignisse und Aufrufschlüssel um die Aufrufidentität erweitern; eindeutiger Index je Ebene, Block und Runde. Root und Altbestand behalten ihre bisherigen Schlüssel. Das Elsa-Bookmark pro wartender Ausführung speichern und beim Fortsetzen gezielt adressieren. `FlowRunner.Resume` sucht heute nur den ersten Treffer desselben Blocknamens.

`Engine.cs` verarbeitet Zustandswechsel unter der bestehenden Run-Sperre. Die wartende Anforderung vor Lock-Erwerb speichern. Nach Erwerb Besitz und Kindstart atomar sichern; beim Ende Exit, Ergebnis und Fortschritt der aufrufenden Ebene in **einer** Transaktion schreiben. Arbeit und Benachrichtigungen erst nach Commit starten. Doppelte oder verspätete Rückmeldungen eines alten Versuchs ändern nichts. `ResumeAll` startet nur offene Arbeit, niemals denselben Aufruf ein zweites Mal.

### Regeln für Ausführung und Bedienung

| Fall | Vorgeschlagenes Verhalten |
| --- | --- |
| Exit, Parallelität und Schleifen | Je Aufruf genau ein erreichter `exit`, auch direkt ab `start`. Erst nach Abschluss aller internen Zweige zurückkehren. Fehlender oder mehrfach erreichter Exit ist ein Fehler; nie „erster gewinnt“. Interne `maxReturns` zählen lokal, ein Rücksprung im Parent erzeugt einen neuen Aufruf. `join: all` am `flow` funktioniert wie bei anderen Schritten. |
| Fehler | Ein fachlicher `fail` ist ein normales Ergebnis. Technische Fehler zuerst lokal behandeln. Unbehandelt: übrige Arbeit dieses Aufrufs stoppen, dann einmal `flow.error` oder den Parent-Schritt blockieren. Unterbrochene externe Aktionen nehmen keinen automatischen Fehlerpfad. |
| Retry | `retry --block gates` wiederholt den gescheiterten Aufruf ab Eintritt mit denselben Inputs und derselben Definition, als neuen Versuch. Andere Parent-Schritte bleiben unverändert. Kein Zurücksetzen des Worktrees. Bei früheren oder unklaren Außenwirkungen vorab anzeigen, was erneut passieren könnte; ohne explizite Bestätigung keine Wiederholung. Solange Arbeit noch laufen könnte, auch mit Bestätigung kein Neustart. |
| Lock | Gleicher Projekt- und Namensraum wie bestehende Block-Locks. Vor dem ersten Kind erwerben, über Schleifen, Rückfragen und Entscheidungen halten. Nach sicherem Ende freigeben, für Retry neu erwerben. Keine zweite Sperre im gesperrten Aufrufbaum: `check` benennt beide Stellen statt eines möglichen Deadlocks. |
| Timeout und Abbruch | Optionale Gesamtfrist ab Lock-Erwerb, einschließlich menschlicher Wartezeit und Dienstunterbrechung. Ohne `timeout` keine Frist. Die früheste äußere oder innere Frist gilt. Timeout betrifft den Aufruf, Abbruch des Root-Runs alle Ebenen. Keine neuen Kinder nach Stopp; bei unbestätigtem Ende keine automatische Freigabe, auch nicht beim Dienstneustart. |

Die belegten Locks **vor** neuen Starts und `ResumeAll` aus den Aufrufen im bestehenden Lock-Mechanismus reservieren. Nicht die Run-Sperre während des Wartens halten. Bei unklarem Stopp nennt die Detailansicht die offene Arbeit. Nur eine Person darf nach Prüfung das Arbeitsende für diesen Versuch mit Begründung bestätigen; kein automatischer Erfolg, Merge oder Worker-Abschluss. Das bloße Ende der Agentenbeobachtung reicht nicht.

### Sicherheit, Anzeige und Auswertung

- **Quality Gates:** `MergeModule.Verify` liest die tatsächlichen Gate-Runden aller relevanten Ebenen desselben Runs und Repositories, nicht die frei wählbaren `returns`. Auch ein Merge im Kind berücksichtigt äußere Prüfungen. Bei Wiederholung zählt kein veraltetes Grün. Fehlende, offene, rote oder zum Commit-Baum unpassende erforderliche Nachweise verhindern den Merge vor dem GitHub-Aufruf. Die interne Beweiskette über Aufrufgrenzen erhalten, ohne interne Outputs in den Parent zu kopieren.
- **Bedienung:** Canvas, `show` und Report zeigen den Aufruf als Schritt. Bei Rückfragen zeigt er „Eingabe nötig“ und öffnet die betroffene Ebene. `alta factory show <run-id> --invocation <id>` zeigt den gewählten Versuch. `decide`, `answer` und internes `retry` prüfen Ebene, Runde und aktiven Versuch. Eskalierte Entscheidungen bleiben menschlich. Ein interner Retry setzt die aktuelle Ausführung fort und erzeugt keinen zweiten Parent-Schritt.
- **Run-Lebenszyklus:** `Continue` prüft auch interne Entscheidungen und mögliche Außenwirkungen, Checkpoints prüfen die tatsächlich arbeitenden Blätter. Nur der Root besitzt Worktrees, archiviert Sessions und meldet den Worker-Abschluss. Die bisherige Unterscheidung zwischen Abbruch, Neustart und `Continue` bleibt erhalten.
- **Insights:** Dauer vom Eintritt bis zum Ende statt Summe paralleler Zeiten. Lock- und Menschenwartezeiten getrennt ausweisen, überlappende Intervalle nicht doppelt zählen. Tokens und Kosten aller Versuche einmal aus den tatsächlichen Agentenbeiträgen aggregieren, Währungen nicht mischen. Subflow-Aufrufe pro Definition und Version innerhalb des Projekts separat auswerten, nicht als weitere Root-Runs zählen. Bereinigte Fakten enthalten keine Rohtexte, Inputs oder Ausgaben.

### Kompatibilität und Rückweg

**Format 4 für den neuen Vertrag.** Alte Leser würden sonst die Grenze ignorieren. Formate 2 und 3 ohne `flow` bleiben nutzbar. Neue Starts alter Aufrufer bis zur expliziten Migration mit konkretem Hinweis anhalten; kein wählbarer Inline-Modus. Bereits gestartete und historische Runs bleiben mit ihrem gespeicherten flachen Graphen, IDs, Call-Schlüsseln und bisherigen Ansichten lesbar bzw. fortsetzbar. Keine nachträglich erfundenen Aufrufdaten.

`alta factory migrate <name> --dry-run` zeigt die Schritte bis Format 4. Zuerst Kinder, dann Aufrufer prüfen. Keine Exporte erraten: bei impliziten Datenflüssen oder unklaren Skriptzugriffen betroffene Stellen melden und die Zuordnung vor Bestätigung klären. Nur bestätigte Einzeldateien mit Sicherung umstellen. `Updates.cs` und Release-Hinweise müssen die Einschränkung für alte Aufrufer ausdrücklich nennen; bereits ausgelieferte Updater prüfen nur Formatnummern. Vor Umstellung Datenbank und Definitionen gemeinsam sichern und bei Rückkehr zur vorherigen Version gemeinsam wiederherstellen.

## Umsetzungsschritte

- [x] 1. **Bestand sichern und Zustandszugriff trennen.** Fixtures für gespeicherte flache Runs und bisherige Formate anlegen. In `Engine.cs`, `Flow.cs`, `Blocks.cs` und `Store.cs` Root-Ressourcen von lokalem Ausführungszustand trennen. Bestehende Tests zunächst ohne Verhaltensänderung grün halten.
- [x] 2. **Vertrag und Snapshot implementieren.** `Definitions.cs`, `Subflows.cs`, `Placeholders.cs`, `WorkflowFormatsPolicy.cs`, `WorkflowMigrations.cs`, `workflow-4.schema.json` und Service-Projekt anpassen. Eingaben, Exits, `reads`, Locks und Aufrufbaum validieren. Neue Starts erst freigeben, wenn Ausführung und Merge-Schutz vollständig sind.
- [x] 3. **Aufrufe ausführbar machen.** SQLite-Upgrade, lokale Elsa-Zustände, atomare Rückgabe, Retry, Lock, Timeout und rekursive Stopp-/Startlogik umsetzen. `Modules.cs` und `Briefing.cs` auf lokale Daten und kollisionsfreie Session-Identitäten umstellen.
- [x] 4. **Schutzregeln erhalten.** `Merge.cs`, `Continue.cs`, `Checkpoints.cs`, `Retention.cs` und Worker-Pfade gegen verschachtelte Aufrufe prüfen. Externe Effekte und offene Entscheidungen bei Vorschau, Bestätigung und Wiederanlauf berücksichtigen.
- [x] 5. **Oberflächen anbinden.** `Contracts.cs`, `Bridge.cs`, `plugin.cs`, `Canvas.cs`, `Facts.cs` und `Report.cs` um Aufrufdetails ergänzen. In `plugin/factory/ui/` die heutige Rekonstruktion aus Punkt-IDs nur für alte Runs nutzen. Inspector, Extraktion, Laufansicht und Insights in DE/EN anpassen. Extraktion bei nicht abbildbaren Datenabhängigkeiten vor dem Schreiben stoppen.
- [x] 6. **Beispiele und Anleitung umstellen.** Beide `quality-gates`-Definitionen, Sample `issue-to-merge` und die Projektworkflows `bugfix` und `feature` samt Fehlerdetails anpassen. `docs/`, `plugin/factory/skills/codealta-factory/SKILL.md` und Formatskript abgleichen. Neue Szenen in `scripts/doc-pictures.py` ergänzen. Aufnahme und Sichtprüfung gehören zur Endprobe unten.

**Stand der Implementierung:** Die Einzeldatei-Vorschau mit `--stdin` verlangt für unklare Skript-, Report- und Umgebungszugriffe je eine an den Entwurf gebundene `--reviewed`-Angabe. Die Altfixture bleibt bytegleich. Eigene Sessions für gleichnamige Kindagenten sind im Plugin-Test belegt. Die regulären Start- und Wiederanlaufpfade sind im Code angeschlossen. Tests laufen ohne externe Aktionen gegen lokale Testdienste und Fake-`gh`; die aktive Installation wurde nicht verändert. Host-Dialoge werden mit einem Fake-Host geprüft. Claude Opus bestätigte im unabhängigen Review die Nacharbeit für Wiederanlauf und Extraktion sowie abschließend die Korrekturen an Check-Ausgaben und Insights. Keine offenen Befunde im Planumfang.

## So wird die Umsetzung abgenommen

- [x] **Vertrag:** In `SubflowTests` ruft ein Parent denselben Subflow zweimal und verschachtelt auf. Interne IDs dürfen gleich heißen. Ein zusätzlicher interner Schritt ändert weder Parent-Graph noch Rückgabe. Ein interner Testwert erscheint in keinem Parent-Prompt, Report oder JSON-Ergebnis.
- [x] **Lauf:** Direkter Exit, parallele Zweige, Join, zwei Ausgänge gleichzeitig, lokaler Fehler, äußerer `error`, Loop-Limits und Retry testen. Beim Neustart vor und nach Rückgabe genau ein Parent-Übergang. Bereits bestätigte Effekte werden beim Wiederanlauf nicht erneut ausgeführt.
- [x] **Sperre:** Zwei Runs mit demselben Lock und ein dritter ohne Konkurrenz. Kein Eintritt zwischen Kindschritten, während einer Frage oder nach Dienstneustart. Bestätigter Abbruch gibt frei, unklarer Stopp nicht. Timeout, dokumentierte Klärung nur durch eine Person und verspätete Antworten des alten Versuchs testen.
- [x] **Schutz:** In `MergeTests` verschachtelte grüne, rote, fehlende, veraltete und nur vorgetäuschte Nachweise prüfen. Bei Ablehnung kein Merge-Aufruf. In `DecisionTests`, `ContinueTests` und `WorkerTrialTests` keine fremde Freigabe, kein zweiter Worktree, kein vorzeitiger Worker-Abschluss.
- [x] **Kompatibilität:** Kopie einer alten Testdatenbank mit aktivem und beendetem Run öffnen. Alten Wait beantworten, Retry und Historie prüfen. Migration mit Vorschau, veralteter Bestätigung, Backup und problematischen Referenzen testen; kein Schreibzugriff bei Ablehnung.
- [x] **Auswertung:** Zwei parallele Kinder mit kontrollierter Uhr und bekannten Kosten ergeben einen Parent-Schritt mit verstrichener Dauer und exakt einmal gezählten Kosten. Detailansicht und gespeicherte Fakten nach Cleanup separat prüfen.
- [x] **Lokale Endprobe:** JS-Syntax und alle sieben JS-Suiten, nach der Desktop-Nacharbeit 438 Service- und 100 Plugin-Tests erfolgreich. Statt des unveränderten `verify.sh` dieselben Prüfschritte mit `dotnet test service/Factory.slnx --no-restore -p:WithoutServicePayload=true -m:1` und `DOTNET_PROCESSOR_COUNT=2`. Formatmanifest schreibfrei, Samples und Zuordnung derselben Aufruf-ID über Canvas-RPC und CLI mit Test-Host geprüft. Alle drei beteiligten Python-Skripte syntaktisch geprüft.
- [x] **Desktop-Endprobe und Bilder (21.12.2026):** `./scripts/canvas-smoke.py` bestand nach der Nacharbeit alle 26 Prüfungen im Wegwerfprofil. Canvas und CLI zeigten denselben Aufruf, dieselbe Runde und dieselbe Testentscheidung. Auch über 4096 Zeichen lange Ausgaben zeigen den Fehler im Aufruf. Insights trennt Hauptlauf und Subflow-Prüfungen. Mit `./scripts/doc-pictures.py --only <Szenen>` in beiden Themes aufgenommen und geprüft; 22 Bilder für 11 Ansichten einschließlich `run-invocation` übernommen. Ohne `--agent`, echte Freigaben oder Eingriff in die aktive Installation.

## Abgrenzung

Keine Gruppen, keine neue Einbettungsoption, keine separate Lock-Queue, kein maschinenübergreifender Lock. Keine Änderungen an anderen Projekten, CodeAlta oder der aktiven Installation. Die vorhandenen uncommitteten Worker- und Human-Decision-Änderungen bleiben erhalten.
