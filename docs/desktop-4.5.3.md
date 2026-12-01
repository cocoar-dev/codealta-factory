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
