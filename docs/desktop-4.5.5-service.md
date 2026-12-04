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

## Stufe 2: Editor und Laufansicht im Canvas

Am selben Tag lief der Canvas **Factory Flow** des Plugins `factory-bridge` in CodeAlta Desktop 4.5.5-feature50.1, bedient über die Oberfläche in einem zweiten Fenster. Befehle wurden dabei nicht getippt.

| Prüfung | Beobachtung |
|---|---|
| Canvas öffnen | Über die Suche („Open canvas: Factory Flow“) öffnete sich der Canvas des Projekts und zeigte „connected“. Nach einem Neustart des Service meldete er sich ohne Zutun wieder verbunden. |
| Das Ziel der Stufe | **Neuer Workflow** `probe`, ein Skript- und ein Warte-Baustein, vier Verbindungen durch Anklicken von Ausgang und Eingang, **Speichern**. Der Service legte `workflow.json`, `script-1.ts` aus der Vorlage, `modules.d.ts` und `tsconfig.json` an. **Skript öffnen** zeigte die Datei im Editor von CodeAlta. Nach zwei geänderten Zeilen lief der Lauf bis zum Warte-Baustein, **revise** führte zurück zum Skript (Runde 2), **approve** beendete ihn als `finished`. Die Ausgabe des Skripts erschien bei Klick. |
| Gabelung und Zusammenführung | Zwei Verbindungen am Ausgang von `start` zu zwei Skripten, beide in ein Kommando mit **Wait for all incoming branches**. Der Ausgang zeigte „next ×2“. Beide Skripte starteten in derselben Millisekunde und liefen je sechs Sekunden; das Kommando startete in dem Moment, in dem das zweite fertig war. |
| Stand ohne Zutun | Der Wechsel von `running` zu `done` erschien 45 Millisekunden nach dem Eintrag in der Datenbank. Ging die Verbindung des Fensters dazwischen verloren (siehe unten), kam der Stand nach zwei Sekunden. |
| Neuer Versuch | Ein Skript scheiterte, weil eine Datei fehlte. Der Baustein zeigte die Meldung und **Retry**; nachdem die Datei da war, lief der Baustein durch. |
| Datei von außen geändert | Mit ungespeichertem Entwurf im Canvas wurde `workflow.json` im Dateisystem geändert. **Speichern** meldete „The file changed since it was read.“ und schrieb nicht; **Reload** zeigte die Änderung von außen. Ohne ungespeicherte Änderungen übernahm der Canvas die neue Datei beim nächsten Lesen. |
| Speichern mit Fehlern | Ein unverbundener Warte-Baustein wurde gespeichert. Die Liste nannte drei Fehler, der Baustein war markiert, **Start run** blieb gesperrt. |
| Zwei Sprachen | Mit der Sprachangabe des Fensters wechselten Oberfläche und Prüfmeldungen zwischen „wait-1.approve: connect the port.“ und „wait-1.approve: Den Port verbinden.“. Der ungespeicherte Entwurf blieb erhalten. |
| Workflow aus Stufe 1 | `review-lint` öffnete sich in einem Testprojekt mit seinem Anzeigenamen und angeordneten Bausteinen. Speichern ergänzte nur `layout`. Der Lauf danach: zwei Agenten-Sessions gleichzeitig, `lint` mit `pass`, Freigabe, `finished`. |
| Inspektor | Umbenennen eines Bausteins nahm seine Verbindungen mit, ein neuer Port erschien am Baustein, **Discard** stellte den gespeicherten Stand wieder her und verwarf einen nie gespeicherten Workflow. |
| Bisherige Factory | `git status` unter `src/`, `ui/` und `tests/` blieb leer. |

### Was der Test zusätzlich gezeigt hat

- **Der Editor von CodeAlta macht aus `modules.d.ts` keine Vorschläge.** In `script-1.ts` brachte `cli.` weder von selbst noch mit `Ctrl+Space` eine Liste, und unvollständiger Code wurde nicht markiert: Der Editor färbt TypeScript nur ein. Die Dateien bleiben für Agenten und andere Editoren, und der Canvas zeigt die Deklarationen unter **Modules**.
- **Mit zwei Fenstern trennt CodeAlta die Verbindung eines Canvas zum Plugin immer wieder.** Ein Aufruf wurde ausgeführt, seine Antwort kam aber nicht an („The RPC connection closed.“), und Ereignisse blieben aus. Das ist der bekannte Fehler des Tasks `m2c5` im Projekt CodeAlta. Der Canvas sendet deshalb jeden Aufruf mit einer Kennung, wiederholt ihn nach einem Verbindungsabbruch, und das Plugin beantwortet dieselbe Kennung nur einmal. Nach einem Abbruch abonniert er die Ereignisse neu und liest den Stand.
- **Nach `alta plugin reload` zeigte das zweite Fenster weiter das alte Skript des Canvas**, bis der Tab geschlossen und neu geöffnet wurde.
- **Ein von selbst gescheitertes Skript scheiterte beim neuen Versuch genauso**, weil der Service die aufgezeichneten Ergebnisse seiner Aufrufe wieder einspielte. Seitdem beginnt ein solcher Baustein beim neuen Versuch von vorn; nach einer Unterbrechung läuft weiter nur der abgebrochene Aufruf erneut.
- React Flow blendet in WebKit einen Baustein aus, dessen Größe es nicht mit dem Baustein zurückbekommt. Der Canvas hält die gemessenen Größen deshalb fest.
- Verbindungen zurück zu einem früheren Baustein liefen hinter den Bausteinen durch und waren kaum zu sehen. Sie laufen jetzt unterhalb der Bausteine.

### Im Hauptfenster, mit nur einem Fenster

Danach lief derselbe Canvas im Hauptfenster, ohne zweites Fenster. Das Skript zählte dabei jeden Verbindungsabbruch und jeden wiederholten Aufruf.

| Prüfung | Beobachtung |
|---|---|
| Verbindung | Kein Abbruch und kein wiederholter Aufruf über den ganzen Test: sieben Mal Speichern, zwei Läufe, zwei Freigaben, ein Wechsel zum Editor-Tab und zurück. |
| Plugin-Reload | Nach `alta plugin reload factory-bridge` lud der offene Tab das neue Skript von selbst und meldete sich wieder verbunden. |
| Bauen mit der Maus | Vier Verbindungen durch Ziehen vom Ausgang zum Eingang, darunter die Schleife zurück. Ein verschobener Baustein stand nach dem Speichern mit seiner Position in `layout`. |
| Tempo | Speichern dauerte rund 20 Millisekunden. Der Wechsel eines Bausteins erschien 19 Millisekunden nach dem Eintrag in der Datenbank, die Freigabe beendete den Lauf nach 54 Millisekunden. |
| Skript öffnen | Öffnete die Datei im Editor-Tab des Hauptfensters; zurück im Canvas startete der nächste Lauf ohne Neuladen. |

### Nicht geprüft

- Der Sprachwechsel über die Einstellung von CodeAlta. Geändert wurde die Sprachangabe des Testfensters, der die Oberfläche folgt.
