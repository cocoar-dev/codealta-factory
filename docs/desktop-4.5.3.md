# Anbindung an CodeAlta Desktop 4.5.3

Am 1. Dezember 2026 lief der erste Vertragstest auf macOS in einer eigenen Entwicklerinstanz mit einem temporären Git-Projekt. Ein kleines projektlokales Source-Plugin rief die öffentlichen Kommandos über `Services.Alta.InvokeAsync` auf. Die folgenden Ergebnisse beziehen sich auf dieses Prüfplugin.

| Prüfung | Beobachtung |
|---|---|
| Source-Plugin laden | Der Host baute das Plugin, meldete null Compilerfehler und registrierte seinen Befehl. Auch das mitgelieferte React-Flow-Beispiel wurde als Projekt-Canvas registriert. |
| Projekt und Session | Mit einem unregistrierten Projektpfad lieferte `session create` den Fehler `project.notFound`. Mit dem im Katalog registrierten Projekt, `--prompt-id factory-probe` und `--worktree` lieferte der Host eine Session-ID, Worktree-Verzeichnis, Branch und das gewählte Profil. |
| Auftrag und Ergebnis | `session send <id> --stdin` lieferte die Run-ID. `session report <id> --include result` meldete `completed` und den erwarteten Text `FACTORY-PROBE-OK` unter `finalAnswer.text`. Der Bericht bezog sich auf `last-turn`. |
| Wiederverwendung einer Session | Nach Beenden und erneutem Starten der Entwicklerinstanz erreichte ein zweiter Auftrag dieselbe gespeicherte Session-ID. Der Host lieferte eine neue Run-ID. Der nachfolgende Bericht enthielt das Ergebnis des zweiten Auftrags. |
| Separater Reviewer im vorhandenen Worktree | Über die Plugin-Schnittstelle erzeugte `session create --worktree-path` eine zweite Session mit eigener ID. `worktreeDirectory` entsprach exakt dem Worktree der ersten Session. |
| Native Review aus dem Plugin | `review request file README.md` lieferte Exit-Code 2, `usage.missingSession`. Die native Anfrage setzt eine Agenten-Session voraus. Die Factory kann eine eigene Planfreigabe im Canvas erfassen. |

Für die Abnahme des Factory-Plugins sind zusätzlich ein ausgeführter Graph, die persistente Factory-Freigabe, Rückkanten mit Befund und die Behandlung einer verlorenen Hostantwort zu prüfen.

## Erster Durchlauf mit dem Paket

Der Host baute das entpackte Factory-Paket (Pluginversion 0.1.0) im Testprojekt ohne Fehler oder Warnungen. Der Projekt-Canvas zeichnete die sechs Blöcke des Demographen. Ein über das Formular gestarteter Import-Auftrag erreichte die menschliche Freigabe in Revision 6.

Nach `plugin reload factory --project` zeigte der zuvor geöffnete Tab die Meldung „The RPC connection closed“. Schließen und erneutes Öffnen des Canvas im selben Space stellte die Verbindung her. Der gespeicherte Lauf und seine Freigabe waren wieder auswählbar. Über „Zur Planung zurückgeben“ erhielt der Plan-Agent ein zusätzliches Kriterium für eine leere Datei. Die zweite Planfassung enthielt das Kriterium samt erwartetem Ergebnis. Die Freigabe von Revision 10 löste den Übergang zur Implementierung aus.

Im Editor wurde über Drag-and-drop ein siebter Block angelegt und der Entwurf gespeichert. Der bereits gestartete Lauf zeigte weiterhin seinen ursprünglichen Graphen mit sechs Blöcken. Die gespeicherten Graphen bestätigten die beiden Knotenzahlen auch in der Projektdatei und im Lauf-Snapshot.

Der erste Auftrag endete in Revision 21 am Endblock. Die Implementierungs- und Review-Sessions hatten unterschiedliche IDs und denselben Worktree. Unabhängig vom Agentenbericht lief dort `python3 -m unittest discover -v` erfolgreich mit drei Tests für fehlende, erfolgreiche und leere Dateien. Nach vollständigem Beenden und erneutem Starten der Entwicklerinstanz zeigte die Laufansicht denselben Auftrag weiterhin als abgeschlossen.

Im Editor wurde anschließend der Ausgang „bestanden“ des Reviewblocks über seine Handles mit dem neu angelegten Endblock verbunden. Die gespeicherte JSON-Definition enthielt die neue Ziel-ID. Für den nächsten Integrationstest wurde der dadurch unerreichbare alte Endblock aus der Testdatei entfernt.

Die optionale native Datei-Review wurde zusätzlich mit einer echten Testsession verglichen. Der Plan-Agent forderte `review request file importer.py` an. Das Sessionjournal enthielt `alta.review.queued`. Damit ist die Anfrage aus einer Agenten-Session bestätigt. Für den grafischen Testlauf blieb die Freigabe im Factory-Tab maßgeblich.

## Nacharbeit im geänderten Graphen

Im zweiten Lauf gab das Test-Memory dem Implementierer vor, einen verlangten Fehlerfall-Test bis zur Nacharbeit auszulassen. Der unabhängige Reviewer beanstandete nachvollziehbar das Fehlen des Tests. Der Verlauf enthielt `implement.next → review.rework → implement.next → review.pass`. Die beiden Implementierungsschritte verwendeten dieselbe Session-ID, ebenso die beiden Reviews. Am Ende erreichte der Lauf in Revision 23 den im Editor neu verbundenen Endblock. Im Worktree bestanden danach beide Tests mit `python3 -m unittest discover -v`.

Der Vertragstest mit einem absichtlich nicht vorhandenen Modellprovider lieferte beim Anlegen der Session `provider.notFound` und Exit-Code 3.

## Worker und Abbruch

In einem dritten Lauf gelangte der Worker bei geschlossenem Canvas zur Planfreigabe. Die Testinstanz wurde in diesem Zustand vollständig beendet. Nach dem Neustart ließ sich genau dieselbe Revision 6 freigeben. Bei erneut geschlossenem Canvas führte der Worker Implementierung, Review, eine Nacharbeit und den Abschluss aus. Die Datenbank zeigte in Revision 23 dieselben Session-IDs vor und nach der Nacharbeit. Drei Tests im resultierenden Worktree bestanden.

Ein abgebrochener zweiter Turn ergab im realen Host eine Besonderheit. `session turns --last 1` lieferte die richtige Run-ID mit `failed`. `session report --include result` lieferte noch die erfolgreiche Antwort des ersten Turns. Der aktuelle Adapter wertet zuerst den eindeutig zugeordneten Turnstatus aus. Der automatisierte Vertragstest prüft diesen Fall.

Die abschließende Prüfung aus einer frischen Quellkopie mit `scripts/verify.sh` baute das Plugin ohne Warnungen und bestand alle fünf Testgruppen. Auch `scripts/prepare-demo.sh` erzeugte ein eigenes Git-Projekt mit einem bytegleichen Plugin, drei versionierbaren Profilen, Memory und Beispielgraph.

## Installation und Update auf 0.1.1

Ein frischer Git-Klon bestand Build und fünf Testgruppen. Sein Demo-Installer erzeugte das Testprojekt. Die beiden erzeugten Paketdateien `factory/plugin.cs` und `factory/ui/factory.js` waren bytegleich mit den im Testhost installierten Dateien.

Während der Abnahme meldete ein ZIP mit auf 1980 normierten Zeitstempeln nach dem Update weiterhin Pluginversion 0.1.0. Der Packer übernimmt jetzt die Zeitstempel der gerade erzeugten Paketdateien. Für die Abnahme lieferte `plugin reload factory --project` ausdrücklich `pluginVersion: 0.1.1`, null Fehler und null Warnungen. Nach dem Öffnen waren auch die beiden älteren Läufe ohne ursprünglich gespeicherten Space wieder im richtigen Projekt sichtbar.

Die explizit als 0.1.1 geladene Version erreichte bei geschlossenem Tab zunächst die Planfreigabe. Nach Freigabe und erneutem Schließen lief sie bis zum neu verbundenen Endblock. Sie endete in Revision 23 nach genau einer Nacharbeitsrunde. Der separat wiederholte Testlauf im entstandenen Worktree bestand mit zwei Tests. Paket-SHA-256 bei der Abnahme: `caada42d2806540952dc33f1d235503b154ef9eb5e982e99d2aa1b53838ee01f`.

## Vergleich mit 4.5.4

Eine temporäre Side-by-Side-Installation von 4.5.4 lud dasselbe Factory-Paket als 0.1.1. Der Host meldete null Compilerfehler und null Warnungen. Das Prüfplugin erzeugte über die öffentliche API eine echte Projekt-Session mit Profil und eigenem Worktree, versandte den Auftrag und erhielt im Abschlussbericht den erwarteten Marker. Ein Build aus dem frischen Git-Klon gegen die 4.5.4-Assemblies und dieselben fünf automatisierten Testgruppen bestanden. Der vollständige grafische Lauf mit Nacharbeit wurde auf 4.5.3 abgenommen.

## Gateway-Abnahme mit Factory 0.3.0

Zwei Läufe verglichen dieselben lokalen PR-Commits. Die einzige Änderung schaltete in `backend/access.json` die Sichtbarkeit eines Kaufbuttons frei. Das Frontend las den Wert über eine API.

| Entscheidung | Tatsächlicher Verlauf |
|---|---|
| Dateipfadregel `frontend/**` | Nein, kein passender Pfad. Der Lauf endete ohne Agenten-Session und ohne Prüfauftrag. |
| Agent mit der Frage „Kann die Änderung einen im Browser sichtbaren Ablauf beeinflussen?“ | Ja. Der anschließende Prüfagent führte im Worktree am PR-Head die Playwright-Suite mit headless Chrome aus. Der Test auf den sichtbaren Button „Kaufen“ bestand mit Exit-Code 0. |

Die automatisierten Tests prüfen zusätzlich falsche Antworttypen, unvollständige Antworten, veraltete Turns, fehlende Diffs, leere Vergleiche, Umbenennungen, Binärdateien, Größenlimit und den Halt bei einem fehlgeschlagenen Test.

## Modellprofile pro Schritt mit Factory 0.4.0

Am 2. Dezember 2026 wurden im Desktop zwei benutzerweite Modellprofile angelegt. Das Gateway erbte den Workflow-Standard mit festem Opus-Modell und geringem Reasoning-Aufwand. Der nachfolgende Playwright-Prüfauftrag verwendete eine eigene Zuweisung zum Quick-Tier mit mittlerem Aufwand. Der Lauf erreichte den Endblock. Die Hostabfrage `session model` der beiden echten Sessions bestätigte `claude-code-mm:opus@low` und `claude-code-mm:sonnet@medium`.

Ein zweiter Projekt-Canvas zeigte beide Profile. Eine dort vorgenommene Umbenennung und Modelländerung wurde im ersten Canvas unter derselben Workflow-Referenz angezeigt. Der abgeschlossene Lauf enthielt weiterhin die ursprünglich verwendeten Profilrevisionen.

## Gateway-Entscheidung aus dem Gespräch mit Factory 0.5.0

Am 2. Dezember 2026 hielt ein Agenten-Gateway beim fehlenden Freigabevermerk in Revision 8. Über **In Session besprechen** wurde die zugewiesene Session geöffnet. Der Agent erklärte auf Rückfrage die Auswirkungen auf den Kaufbutton. Nachdem der Tester die Prüfung ausdrücklich verlangte, rief der Agent über sein CodeAlta-MCP-Tool `factory decide` mit der Versuchskennung und `true` auf. Die gespeicherte Historie wies genau einen ausdrücklich aus der Session gemeldeten Ja-Übergang aus. Der Playwright-Schritt lief anschließend im ursprünglichen Lauf, der in Revision 14 den Endblock erreichte.

## Angehaltener Prüfauftrag und freigegebenes Lernen mit Factory 0.6.0

Am 2. Dezember 2026 fand ein echter Prüfagent im Dev-Host das Testwerkzeug `factory-tool-check` nicht im PATH. Er meldete das Hindernis über `factory block`. Der Lauf blieb in Revision 6 am Prüfschritt. Über **In Session besprechen** erhielt der Agent den Pfad zu einem ausführbaren Testwerkzeug. Er rief es im selben Worktree auf, meldete die Ausgabe `FACTORY_TOOL_CHECK_OK` und Exit-Code 0 und schloss mit `factory complete` denselben Versuch ab. Revision 7 erreichte den Endblock.

Die Session schlug getrennt einen neuen Schritt-Prompt und gemeinsamen Workflow-Kontext vor. Als beide Vorschläge ausstanden, zeigte Git keine Änderung der Workflowdatei. Im Test-Canvas wurde der Prompt mit dem konkreten Werkzeugpfad übernommen und der allgemeinere Kontext abgelehnt. Auf der Platte änderte sich nur der Schritt-Prompt. Der erste Lauf behielt seine ursprünglichen Anweisungen. Ein weiterer Lauf aus dem freigegebenen Entwurf führte dasselbe Werkzeug ohne Rückfrage erfolgreich aus.

## Langer Agententurn mit Factory 0.6.1

Für Task `7st3` führte ein Prüfagent am 2. Dezember 2026 im Desktop-Testhost einen lokalen Testbefehl mit eingebauter Verzögerung aus. Der Versand mit `--no-wait` lieferte eine Bestätigung ohne Turn-ID. Die Factory ordnete die ID anhand der Versuchskennung zu, während der Turn noch lief, und speicherte sie in SQLite. Der Testbefehl brauchte 55,047 Sekunden. Der Host meldete einen abgeschlossenen Turn mit 59,266 Sekunden Dauer und genau einem Toolaufruf. Der Workflow erreichte den Endblock mit demselben Versuch und ohne erneuten Versand.

Der automatisierte Adaptertest deckt Bestätigungen mit und ohne Turn-ID ab. Der Wiederaufnahmetest simuliert eine verlorene Antwort auf den Versand und verfolgt die bereits laufende Bearbeitung bis zum Ergebnis.

## Gemeinsamer Workflow-Start mit Factory 0.7.0

Am 2. Dezember 2026 startete eine Projekt-Session in einem separaten Testklon zweimal den benannten Workflow `bugfix` für Playground-Issue #1. Die beiden Belege enthielten dieselbe Lauf-ID und nacheinander `reused: false` und `reused: true`. Der Aufruf aus dem Factory-Editor mit demselben Issue öffnete anschließend denselben Lauf. Die Datenbank enthielt genau einen Lauf mit einer Planungssession am Freigabepunkt. Die Rückgabe des Startbefehls öffnete diese Laufansicht auch direkt per Canvas-Input. Auf GitHub wurden keine Tickets, Labels oder Kommentare geändert.

Als Basis stand im Plan der Zielcommit `b65d632` von `origin/main`, obwohl der Checkout auf dem separaten Branch `acceptance-other-branch` bei `f64db45` stand. Automatisierte Tests prüfen zusätzlich das Holen der Basis bei abweichendem HEAD und lokalen Änderungen, die explizite SHA im Worktree-Aufruf sowie acht gleichzeitige Starts, eindeutige Registrierung und Wiederzustellung nach Abschluss.

## Analyse und Agentenpool mit Factory 0.8.0

Am 2. Dezember 2026 lief im isolierten Desktop-Testprojekt ein manuell gestarteter Graph aus Analyse, Agentenpool und anschließendem Quality Gate. Der Inspektor nahm ein weiteres Projektprofil per Drag-and-drop auf und entfernte es wieder. Die Analyse erzeugte drei Pakete. UI und Daten lasen unabhängig voneinander zwei Dateien. Ihre Turns überschnitten sich um rund drei Sekunden. Das zusätzliche eingeplante Profil für Architektur wurde für diesen Auftrag nicht verwendet.

Nach beiden Leseergebnissen erzeugte ein temporärer Spezialist im gemeinsamen Worktree die Datei `joined.txt` mit `ImportDialog:42`. Die adaptive Poolregel verlangte für dieses Schreibpaket ein Review. Die getrennte Reviewer-Session bestätigte den Inhalt. Erst nach Ende ihres Turns startete das Quality Gate. Es führte `python3 verify.py` erfolgreich aus und der Lauf erreichte den Endblock. Die temporäre Rolle erzeugte keine Projektprofildatei.

Die automatisierten Tests decken unter anderem leere Paketlisten, verbotene Profile, Zyklen, parallele Lesepakete, exklusives Schreiben, Abhängigkeiten, Review/Nacharbeit samt Rundenlimit, die Wiederaufnahme nach verlorenen Hostbelegen und das Warten auf das Ende eines Turns nach dessen expliziter Ergebnismeldung ab.

## Deterministisches Quality Gate mit Factory 0.9.0

Am 2. Dezember 2026 startete im Dev-Canvas ein isoliertes .NET-Projekt einen Workflow aus Start, Quality Gate und Ende, ohne Arbeitsauftrag oder Modellprofil. Das konfigurierte Programm war `dotnet` mit den Argumenten `format`, `whitespace`, `GateDemo.csproj`, `--no-restore` und `--verify-no-changes`.

Ein absichtlicher Formatierungsfehler in `Demo.cs` führte zu Exit-Code **2**. Der Lauf blieb am Gate stehen und zeigte die WHITESPACE-Diagnosen aus stderr. Nach der Formatkorrektur wurde derselbe Lauf mit **Neuen Versuch starten** fortgesetzt. Der zweite Aufruf lieferte Exit-Code **0** und erreichte den Endblock. Die persistierten Ergebnisse und der Canvas zeigten beide Exit-Codes, die Sessionliste des Laufs blieb leer.

Die automatisierten Tests prüfen zusätzlich das Verhalten bei fehlendem Programm, Timeout und Abbruch, begrenzte Prozessausgaben, wörtliche Argumente, den festgehaltenen Git-Stand, alternative Fehlerkanten, Rundenlimit und Schutz vor doppelter Ausführung.

## Eingebettete Elsa-Runtime mit Factory 0.10.0

Am 2. Dezember 2026 startete im Dev-Canvas der Lauf `0d9397f1c2764871b1882cfe5eb91496` mit zwei Modell-Prompts. Beide verwendeten `claude-code:sonnet@medium`. Während der erste Turn einen 55 Sekunden dauernden Werkzeugaufruf ausführte, wurde der Canvas geschlossen und das globale Plugin neu geladen. Der Host bestätigte den Reload um 20:50:20 UTC. Der erste, schon vor dem Reload gestartete Turn endete um 20:51:16 UTC. Bei geschlossenem Canvas startete anschließend der zweite Prompt im selben Worktree.

Die Turnliste enthielt je Session genau einen Turn. In Elsas gespeichertem Output standen beim ersten Schritt `ELSA-42` und beim zweiten `Empfangen: ELSA-42`. Der Lauf erreichte den Endblock. Die Integrationstests prüfen zusätzlich die Wiederaufnahme nach einem Gespräch in der blockierten Session, wiederholte Ergebniszustellung und den Abbruch während der Plugin-Deaktivierung.

Ein früherer Lauf mit erschöpfter Providerquote zeigte eine Grenze der Turnzuordnung. CodeAlta markierte den ersten Turn als fehlgeschlagen und beantwortete den Auftrag mit einem neuen Fallback-Turn. Der Workflow hielt am fehlgeschlagenen Turn. Die Antwort des Ersatzmodells ließ sich dem erwarteten Turn nicht zuordnen.

## German and English in Factory 0.12.0

In the December 2 desktop check, the gateway inspector, palette, graph labels and validation messages followed changes to the window language. A custom label containing the German word “Nacharbeit” and the unsaved draft survived the switch.

The English **Release notes** example completed in run `8b69bf230cb94d6caa557601df4bf3b1`. Its two prompt steps used separate `claude-code:sonnet@medium` sessions and produced “Members can now complete checkout from their cart.” Switching the completed run to German displayed “Abgeschlossen” and “Auftrag gesendet.” Switching back displayed “Completed” and “Task sent.” The model output kept its original wording in both views.
