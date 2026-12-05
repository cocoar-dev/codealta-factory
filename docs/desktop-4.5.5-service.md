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

## Stufe 3: der Agenten-Baustein

Am selben Tag liefen Workflows mit dem Baustein `agent` in CodeAlta Desktop 4.5.5-feature50.1, bedient über den Canvas im Hauptfenster. Das Testprojekt war ein Git-Repository mit eigenem `origin` (ein lokales Bare-Repository) und dem Zielbranch `develop`. Die Agenten liefen über das Modellprofil `schnell` (Tier `quick`, Reasoning `low`).

| Prüfung | Beobachtung |
|---|---|
| Der Agent wählt den Port | Ein Baustein mit den Ports `warm` und `kalt` fragte nach einer Farbe und wählte danach `warm` für Orange und `kalt` für Blau. Seine `summary` stand in der Ausgabe. |
| Rückfrage in der Session | Der Agent stellte seine Frage, der Baustein stand auf `asks` mit der Frage und einem Fragezeichen am Graphen. **Open session** öffnete die Session. Nach der Antwort dort lief der Lauf ohne Klick im Canvas weiter. |
| Modellprofil | Im Canvas angelegt und dem Baustein gegeben. Die Session lief auf `claude-code-mm:sonnet@low`, dem ersten Modell des Tiers `quick`, im Space des Canvas und ohne das Recht, weitere Sessions zu starten. |
| Start aus einem Workitem | Der Canvas listete das offene Workitem des Projekts. Der Lauf zeigte Quelle, Basis (`develop` mit Commit) und Worktree. Ein zweiter Start für dasselbe Workitem lieferte denselben Lauf. |
| Abnahme: „Issue bis Merge“ | `examples/issue-to-merge` lief vom Workitem bis zum Merge: Triage mit sieben Kriterien, Umsetzung, Review, `lint` bestanden, `tests` gescheitert, Umsetzung und Review in Runde 2, beide Kommandos bestanden, Commit und Push des Branches, Merge. `origin/develop` stand danach auf dem neuen Commit mit `importer.py` und `test_importer.py`. Für den Test scheiterte das Kommando `tests` beim ersten Lauf absichtlich. |
| Eine Session je Baustein | Der Lauf hatte fünf Sessions, eine je Agenten-Baustein. Die zweite Runde von `implement` und `review` ging in dieselbe Session wie die erste. |
| Ein Worktree je Lauf | Alle fünf Sessions und beide Kommandos arbeiteten im selben Worktree. Im Projektordner blieb `git status` bis auf `.alta/` leer, und er stand weiter auf dem alten Commit. |
| Plugin-Reload mitten im Lauf | `alta plugin reload factory-bridge`, während die Triage arbeitete. Der Lauf ging weiter, ohne zweite Session und ohne zweiten Auftrag. |
| Service-Ende mitten im Lauf | Der Service wurde beendet, während `publish` arbeitete, und neu gestartet. `publish` und `merge` liefen zu Ende. |
| Service-Ende bei offener Rückfrage | Nach dem Neustart stand der Baustein weiter auf `asks`. Die Session hatte einen Turn, der Lauf eine Session. Die Antwort danach beendete den Baustein. |
| Abschlussbericht | Im Canvas und mit `alta flow report`: Workflow, Quelle, Auftrag, Basis, Worktree, die Zusammenfassungen von Triage, Umsetzung und Review, die gemeldeten Dateien und Prüfungen, die Kommandos mit Exit-Code. |
| Bisherige Factory | `git status` unter `src/`, `ui/` und `tests/` blieb leer. |

### Was der Test zusätzlich gezeigt hat

- **CodeAlta lehnt den eigenen Worktree eines Projekts ab, das über einen Symlink registriert ist.** Das Testprojekt lag zuerst unter `/tmp/…`, auf macOS ein Symlink nach `/private/tmp`. Die erste Session legte den Worktree an, die zweite bekam für `--worktree-path` die Antwort `worktree.otherRepository: … is not a checkout of the repository of project …`. Unter `/private/tmp/…` registriert lief derselbe Workflow durch.
- **`alta canvas open` meldete einmal `shown: true`, ohne dass der Tab erschien**, direkt nachdem ein Tab desselben Canvas für ein anderes Projekt geschlossen worden war. Der zweite Aufruf öffnete ihn.
- Der Service wurde beide Male hart beendet: `service.json` blieb liegen, und das Plugin verband sich nach dem Neustart trotzdem von selbst.

### Nicht geprüft

- Der Start aus einem GitHub-Issue: Weder dieses Repository noch das Testprojekt hat ein `origin` auf GitHub. Verglichen wurde nur, dass das Plugin die Felder liest, die `alta issue show` für ein echtes Issue liefert. Der Service ist durch Tests mit einer nachgebildeten Quelle gedeckt.
- Die Benachrichtigung von CodeAlta bei einer Rückfrage. Der Service hat sie ausgelöst; ob sie erschien, wurde nicht beobachtet.
- Ein echter Lauf gegen `cocoar-ui-vue` mit Pull Request und Merge auf GitHub.
- Eine abgelehnte Modellwahl beim Anlegen einer Session.

## Gruppen und Subflows

Am 5. Dezember 2026 im Hauptfenster von CodeAlta Desktop 4.5.5-feature50.1 geprüft, mit dem privaten Sandbox-Repository `windischb/factory-sandbox`: ASP.NET Core mit Vue, die Gates `format`, `build`, `lint`, `architecture` und `tests`, und der Workflow `github-issue-fix` vom Issue bis zum Merge.

| Prüfung | Beobachtung |
|---|---|
| Gruppe auf dem Board | Die Gruppe „Checks“ aus `lint` und `architecture` stand als ein Knoten an der Stelle von `lint`. Ihre Verbindungen waren zu `pass → tests` und `fail → fail` zusammengefasst. |
| Gruppe öffnen | Ein Doppelklick öffnete die Ebene „Quality gates › Checks“: `lint` und `architecture` an ihren Plätzen, links `build` („Kommt von hier“), rechts `tests` und `fail` („Führt hierhin“). Das Board darunter blieb unverändert. |
| Subflow im Editor | Der Block `gates` zeigte „↳ quality-gates“ mit den Ports `pass` und `fail`. **Subflow öffnen** zeigte `quality-gates`, **Zurück zu github-issue-fix** führte zurück. |
| Echter Lauf mit Subflow | Issue #3 lief über den Canvas: triage, implement, `gates.format` bis `gates.tests`, review, publish, merge, alle in der ersten Runde, in vier Minuten. PR #6 wurde gemergt, das Issue geschlossen. Der Bericht nennt die fünf `gates.*`-Kommandos. |
| Subflow in der Laufansicht | Der Subflow stand als „Quality gates“ auf dem Board, der genommene Weg grün. Ein Klick öffnete die Ebene mit den Ständen der Gates und dem erreichten Ausgang `pass`. |
| Subflow allein | `quality-gates` mit einem Freitext-Auftrag gestartet: fünf Gates im Projektordner, Ende am Ausgang `pass`, im Bericht „Ausgang: pass“. |

### Was der Test zusätzlich gezeigt hat

- **Aufklappen an Ort und Stelle passt nicht zu einer Schlange.** Positionen, die zugeklappt lesbar sind, überlagern aufgeklappt die Zeile darunter und umgekehrt. Deshalb öffnet sich eine Gruppe jetzt in einer Ebene über dem Board.
- Der Agent löste Issue #3 im Frontend, indem er `/api/books` und `/api/loans` zusammenführte. Die Architektur-Falle zwischen den Modulen trat so gar nicht auf.

### Nicht geprüft

- Ein echter Lauf, in dem ein Gate des Subflows scheitert und der Lauf zum äußeren `implement` zurückgeht. Das decken die Tests des Service ab.
- Eine Gruppe im Editor mit Rahmen und Shift markieren: Markiert wurde über die Datei, weil sich der Rahmen aus dem Werkzeug nicht ziehen ließ.

### Danach: nur noch Subflows

Gruppen brachten mit jedem Schritt neue Fragen: Ports, die sich aus zufälligen Kanten ergeben, Bearbeiten im Inneren, Gruppen in Gruppen. Sie sind deshalb wieder entfernt. An ihre Stelle tritt **Als Subflow auslagern**, im Hauptfenster geprüft: `lint` und `architecture` aus `quality-gates` markiert (Cmd und Klick) und als `checks` ausgelagert. Der Block `checks` stand an der Stelle von `lint`, mit den Ports `pass` und `fail`; der neue Workflow hatte Start, die beiden Bausteine und die Ausgänge `pass` und `fail`. Gespeichert meldete der Service keinen Fehler. Danach wurde der Test zurückgenommen.

## Rückfragen über die Quelle

Am 5. Dezember 2026 mit CodeAlta Desktop 4.5.5-feature50.1 und dem Sandbox-Repository `windischb/factory-sandbox` geprüft, Workflow `github-issue-fix`. Der Service lief aus dem Branch mit `Factory__QuestionPoll=00:00:30`, damit das Nachfragen nicht drei Minuten dauert.

| Prüfung | Beobachtung |
| --- | --- |
| Alter wartender Lauf | `1b17aabd761b` wartete seit der Version davor an `triage`. Nach dem Neustart des Service stand die gespeicherte Frage einmal als Kommentar mit Marker an Issue #2, auf Deutsch, mit dem Label `needs-info`, und der Baustein nannte den Kommentar. |
| Antwort auf GitHub | Ein Kommentar und das Entfernen des Labels: 17 Sekunden später lief `triage` weiter, in derselben Session, deren zweiter Turn mit `Factory <id> reply <turn>` begann und die Antwort enthielt. Die gespeicherte Quelle des Laufs hatte danach alle Kommentare. |
| Bis zum Merge | Der Lauf lief durch implement, die fünf Gates, review, publish und merge in der ersten Runde. PR #9 wurde gemergt, Issue #2 geschlossen. Das Ergebnis von `triage` und damit der Bericht beschreiben genau die Antwort: Titel, Autor und Jahr, beide Richtungen, Bücher ohne Jahr am Ende. |
| Kommentar während des Laufs | Ein Kommentar an Issue #2, während `triage` arbeitete, stand mit Autor und Zeit im Auftrag von `implement`. |
| Gelöschte Session | Ein zweiter Lauf für das neue, absichtlich vage Issue #8 fragte an `triage`. Die Session wurde im Fenster gelöscht, danach kam die Antwort mit `/factory continue` statt über das Label. Eine neue Session entstand; ihr Auftrag enthielt die Frage mit Marker, die Antwort und den Satz zu früheren Fragen. Sie fragte nicht noch einmal und schloss die Triage ab. Die Zeile `/factory continue` stand nicht in der Antwort an den Agenten. |
| Neuer Lauf nach einem Abbruch | Lauf abgebrochen, neuer Lauf für Issue #8: `triage` übernahm die Antwort aus den Kommentaren („Lent/Available, Standard All“) und fragte nicht. Am Issue kam kein Kommentar dazu. |
| Neustart bei offener Frage | Der Service wurde neu gestartet, während `triage` von #8 an der Frage wartete. Am Issue kam keine zweite Frage dazu. |

### Was der Test zusätzlich gezeigt hat

- **Eine gelöschte Session ließ den Baustein zuerst scheitern.** Schickte der Service die wartende Anfrage erneut, rückte das Plugin nur den gelesenen Turn vor und behielt die erste Anfrage, die noch kein `After` hatte. Die Prüfung „Session weg, während der Agent auf eine Antwort wartet“ griff deshalb nie. Seitdem behält das Plugin die zuletzt gesendete Anfrage. Für den weiteren Test wurde der Baustein in der Datenbank auf `asking` zurückgesetzt.
- Weil der gescheiterte Turn die Frage am Issue als erledigt meldete, entfernte die Factory dabei das Label. Ein Baustein, der scheitert, lässt so kein verwaistes `needs-info` zurück.

### Nicht geprüft

- Eine Antwort in der Session bei einem Lauf aus einem Issue (Label entfernen, Antwort als Kommentar). Das decken die Tests des Service ab.
- `gh` ohne Anmeldung.
