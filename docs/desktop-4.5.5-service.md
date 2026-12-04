# Factory-Service mit CodeAlta Desktop 4.5.5

Am 4. Dezember 2026 lief der Durchstich der Stufe 1 auf macOS mit CodeAlta Desktop 4.5.5-feature50.1: der Factory-Service als eigener Prozess auf `127.0.0.1:5187`, das Plugin `factory-bridge` global geladen, das Projekt dieses Repositorys als Testprojekt. Die Agenten-Sessions liefen auf dem Tier `quick`.

Der Test-Workflow entsprach [demo/.alta/factory/workflows/review-lint](../demo/.alta/factory/workflows/review-lint/workflow.json): zwei Skript-Bausteine in parallelen Ästen, die je einen Agenten fragen, ein Kommandozeilen-Baustein mit `join`, danach ein Warte-Baustein.

| Prüfung | Beobachtung |
|---|---|
| Plugin laden | CodeAlta baute das Ein-Datei-Plugin mit `#:package Cocoar.SignalARRR.Client@6.0.0-beta.2` und `#:include "Contracts.cs"` ohne Fehler und registrierte `alta flow`. `/health` meldete danach eine Verbindung. |
| Lauf von Anfang bis Ende | `alta flow start --workflow desktop-review --stdin` lieferte sofort einen Lauf, der an `security` und `usability` wartete. Zwei Sessions arbeiteten gleichzeitig. Danach lief `lint` mit Exit-Code 0, und der Lauf wartete an `approval`. `alta flow decide … --port approve --note passt` beendete ihn; `alta flow show` zeigte die Ausgaben aller vier Bausteine. |
| Plugin-Reload mitten im Lauf | `alta plugin reload factory-bridge`, während beide Sessions arbeiteten, zweimal hintereinander. Der Lauf erreichte `approval`. Zum Lauf gab es genau zwei Sessions. |
| Service-Neustart mitten im Lauf | Service beendet, 1,5 Sekunden nach dem Start eines zweiten Laufs. Der Prozess endete innerhalb einer Sekunde und löschte `service.json`. Nach dem Neustart war das Plugin nach 2 Sekunden wieder verbunden. Die Skripte liefen von vorn, fanden ihre Aufträge wieder, und der Lauf erreichte `approval` mit genau zwei Sessions. |
| Service-Ende während eines Tools | Ein Baustein mit `sleep 20`. Nach dem Neustart stand der Lauf auf `blocked`, der Baustein auf `failed` mit der Meldung „The service ended while 'cli.run' was running …“. Das Tool war bis dahin einmal gelaufen. `alta flow retry … --block lint` führte es genau einmal erneut aus, und der Lauf endete. |
| Aufruf ohne Token | `curl http://127.0.0.1:5187/health` lieferte 401, mit dem Token aus `service.json` die Antwort. Die Datei hatte die Rechte `-rw-------`. |
| Bisherige Factory | `git status` unter `src/`, `ui/` und `tests/` blieb leer. Das Plugin `factory` wurde nicht berührt. |

## Was der Test zusätzlich gezeigt hat

Beim Ende des Service lief das `sleep 20` des Tools weiter: Der Service hatte den Abbruch ausgelöst, sich aber beendet, bevor das Tool gestoppt war. Ein neuer Versuch wäre so neben dem alten Lauf des Tools gelaufen. Seitdem wartet der Service beim Beenden, bis seine Tools gestoppt sind; ein Test prüft, dass der Prozess des Tools danach nicht mehr existiert. Mit dieser Änderung wurde der Desktop-Test nicht wiederholt.

Fehler des Service kamen bei `alta flow` zuerst nur als „The server failed to handle this call“ an, weil SignalARRR die Meldung unbekannter Ausnahmen zurückhält. Seit der Service sie als Anwendungsfehler sendet, nennt `alta flow start` den Grund, zum Beispiel „a: unknown type 'magic'.“ für einen fehlerhaften Workflow und „There is no run '…'.“ für eine unbekannte Kennung.

Ein Positionsargument wie `<run-id>` muss bei `XenoAtom.CommandLine` als Argument angemeldet werden (`Add("<run-id>", …)`). Als bloßer Hilfetext wies CodeAlta den Aufruf mit „Unexpected argument“ ab.

## Nicht geprüft

- Zwei CodeAlta-Instanzen gleichzeitig am selben Service. Die Zuordnung eines Auftrags zur Verbindung seines Laufs ist nur durch einen Test mit nachgebildeten Verbindungen gedeckt.
- Ein Absturz des Service statt eines geordneten Endes.
- Eine Rückfrage eines echten Agenten. `agent.Ask` mit Rückfrage ist durch Tests mit nachgebildeten Antworten gedeckt.
- Windows und Linux.
