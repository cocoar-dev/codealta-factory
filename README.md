# Factory for CodeAlta Desktop

## English quick start

Factory adds a project workflow editor to CodeAlta Desktop. Build a workflow from model prompts, specialist pools, decisions and command-line quality gates. The editor follows the Desktop display language. German and English are supported, with English as the fallback. You can switch languages while editing. Workflow names, your prompts, model output and tool logs keep their original text. New runs use their launch language for generated agent instructions. From a project session you can choose it explicitly with `alta factory start --workflow release-notes --locale en --stdin`.

For a demo in CodeAlta Desktop:

1. Build the plugin with `./scripts/verify.sh` (requires the .NET 11 SDK, CodeAlta installed as a global dotnet tool, Python 3 and Node.js). Extract `dist/factory.zip` into `~/.alta/plugins/` and load it with `alta plugin reload factory --global`.
2. Run `./scripts/prepare-demo.sh /tmp/factory-demo` with a new directory. Make an initial Git commit there so CodeAlta can create a worktree. Open that project in CodeAlta with an available model provider.
3. In **Settings → General → Language**, choose **English**. In the project menu open **Factory**, select **Release notes** and click **Start run**. Try “Members can now complete checkout from their cart.”
4. Open **Runs** to inspect the two model sessions and the final text. Each step receives the previous result. To build a different workflow, choose **Manage workflows**.

[English example workflow](demo/.alta/factory/workflows/release-notes.json)

## Factory-Service

Die Factory wird auf einen eigenen Prozess umgebaut, der Workflows als Elsa-Workflows ausführt: aus Agenten-, Skript-, Kommando- und Warte-Bausteinen, gebaut und verfolgt im Canvas **Factory Flow** des Plugins `factory-bridge`. Er läuft neben der hier beschriebenen Factory: [service/README.md](service/README.md).

## Deutsche Anleitung

Der Editor folgt **Einstellungen → Allgemein → Sprache**. Der Sprachwechsel erhält offene Entwürfe. Der Lauf merkt sich seine Startsprache für die generierten Agentenaufträge. Über die CLI lässt sie sich mit `--locale de` oder `--locale en` festlegen. Ältere freie Verlaufs- und Sitzungstexte werden im Original angezeigt.

Im Projektmenü öffnet **Factory** einen grafischen Ablauf für einen Softwareauftrag. Der Plan-Agent formuliert Ziel, Kriterien und Besetzung. Eine Person gibt die gezeigte Revision frei. Der Implementierer arbeitet in einem eigenen Git-Worktree. Ein Reviewer prüft ihn in einer separaten Session. Ein Befund geht mit dem zugehörigen Kriterium an denselben Implementierer zurück.

![Factory-Editor mit Palette, sechs verbundenen Blöcken und Rückkanten](docs/factory-editor.png)

## Bauen und prüfen

Voraussetzungen sind ein .NET-SDK mit `net11.0`, CodeAlta als globales dotnet-Tool, Python 3 und Node.js. Die Projektdatei sucht die Assemblies von CodeAlta im Tool-Speicher unter `~/.dotnet/tools/.store/codealta/`, unabhängig von Version und Plattform. Liegt CodeAlta woanders oder dort in mehreren Versionen, vor dem Build `CodeAltaHome` auf den Ordner mit `CodeAlta.Plugins.Abstractions.dll` setzen. SQLite bindet der Build aus diesem Ordner ein, also in der Version des Hosts. Dazu kommt das Paket `Elsa.Workflows.Core` 3.10.3. Beim ersten Plugin-Build benötigt Desktop Zugriff auf Elsa und dessen Abhängigkeiten über NuGet oder den lokalen Paketcache.

```sh
dotnet build Factory.csproj
./scripts/verify.sh
```

Der zweite Befehl prüft die JavaScript-Syntax, erzeugt **dist/factory.zip** und kompiliert den darin enthaltenen C#-Quelltext gegen die installierte API. Anschließend laufen die Vertragstests und die SQLite-Integrationstests. Zum reinen Paketieren genügt `python3 scripts/package.py`. Das Archiv enthält das C#-Plugin und die JavaScript-Module unter `factory/ui/`. Die entpackte Kopie liegt in `dist/factory/`.

## Factory global installieren

Entpacke `dist/factory.zip` unter `~/.alta/plugins/`. Dadurch liegt der Einstiegspunkt unter `~/.alta/plugins/factory/plugin.cs`. Aktualisiere das Paket künftig an dieser Stelle. In CodeAlta Desktop lädt `alta plugin reload factory --global` das Plugin. Mit `alta plugin status factory --global` prüfst du Version und Verzeichnis. Projekt-Workflows, Rollen, Memory und bestehende Läufe bleiben beim jeweiligen Repository.

## Demo-Projekt einrichten

Ein neuer Demo-Checkout braucht einen ersten Git-Commit, damit CodeAlta den Implementierungs-Worktree anlegen kann. Für einen frischen, noch nicht existierenden Zielordner:

```sh
./scripts/prepare-demo.sh /tmp/factory-demo
cd /tmp/factory-demo
git add . && git commit -m "Importformular für den Factory-Test"
```

Das Skript kopiert die Demo samt versteckter Projektdateien und initialisiert das Repository. Den ersten Commit erstellt der separate Git-Befehl. Für den Beispielauftrag müssen auch die Projektprofile, die Memory-Dateien, der Workflow und das Importformular aus `demo/` im Testprojekt liegen.

1. Die Desktop-Testinstanz aus dem Demo-Verzeichnis starten. Das Projekt im Katalog des Testhosts registrieren und im gewünschten Space öffnen. Für die drei Agenten wird ein einsatzbereiter Provider benötigt.
2. Den Status der globalen Factory-Installation prüfen.
3. Im Projektmenü **Factory** öffnen. Nach einem Reload unter **4.5.3** kann der offene Tab **„The RPC connection closed“** anzeigen. Den Tab schließen und im selben Projekt und Space erneut öffnen. Die gespeicherten Läufe erscheinen wieder.
4. Den Testauftrag aus der Demo-README einfügen und **Lauf starten** wählen. Im Plan Ziel, Kriterien und Profile prüfen. Für die Rückgabe einen Änderungswunsch eintragen. **Revision freigeben** startet die Umsetzung dieser Planfassung.
5. Unter **Läufe** den Auftrag auswählen. Die hervorgehobenen Kanten zeigen den durchlaufenen Pfad. Unter **Verlauf** lassen sich Versuche, Ergebnisse und Sessions öffnen. Bei einem negativen Review geht der konkrete Befund mit Kriterium in den bisherigen Worktree. Am Rundenlimit entscheidet die Person über eine weitere Nacharbeit.

After a run finishes, open **Runs → Run details → Completion report**. The report combines agent-reported outcomes, evidence, limitations and Git status with recorded quality-gate results. **Copy as Markdown** prepares a draft for an issue comment or PR description. Publication is manual.

If a session reports a blocker or returns text that needs clarification, a question mark on the corner of the affected block opens its outstanding questions and session links. A count appears for multiple questions. The workflow editor includes runs of the selected workflow, and the run view shows the selected run. A Desktop notification also links to that session. Answer there so the agent can submit its result for the existing attempt.

## Projekt-Workflows verwalten

Öffne **Factory** im Projektmenü. In einem leeren Projekt wähle **Workflow anlegen**, gib einen Namen ein und klicke auf **Anlegen**. Wähle anschließend **Start** in der Palette, füge die weiteren Bausteine hinzu, verbinde sie und speichere den Ablauf.

Das Auswahlfeld wechselt zwischen den gespeicherten Workflows dieses Projekts. **Workflows verwalten** bietet Anlegen, Umbenennen, Duplizieren und Archivieren. Die Kopie übernimmt den aktuellen Entwurf einschließlich lokaler Änderungen. Ein neuer Workflow erhält aus seinem Namen eine feste ID für CLI-Aufrufe und die Zuordnung seiner Läufe und Lernvorschläge. Umbenennen ändert den Anzeigenamen. Archivierte Workflows lassen sich in der Verwaltung wiederherstellen. Ihre früheren Läufe bleiben unter **Läufe** verfügbar.

## Start from a CodeAlta task or a GitHub issue

In **Start run → Task source**, choose **CodeAlta work item** to select an open task from the current project, **GitHub Issue** to enter an issue number, or **Free text**. The workflow stores the selected task’s full ID, title, summary and Markdown at launch. You can also use `alta factory start --workflow ui-bugfix --work-item h474 --target-branch develop` from the project session. A local task requires no GitHub issue. As with other starts, an explicit target branch is resolved against origin. Creating the task alone does not run the workflow or change its status.

## Workflows aus der Projekt-Session starten

Unter **Lauf starten → Auftragsquelle** stehen **Freitext**, **CodeAlta-Workitem** und **GitHub Issue** zur Wahl. Für eine lokale Projektaufgabe akzeptiert die CLI `--work-item` mit der vollständigen ID oder Kurz-ID. Mehrfache Starts derselben Aufgabe im selben Projekt und Workflow liefern denselben Lauf.

Frage zum Beispiel „Welche Workflows gibt es hier?“ oder „Starte den Bugfix-Workflow für Issue #3 auf main“. Der Agent kann über sein CodeAlta-Tool die gespeicherten Abläufe auflisten und einen davon starten:

```text
alta factory list
alta factory start --workflow bugfix --issue 3 --target-branch main
```

Die Workflow-ID ist der Dateiname unter `.alta/factory/workflows/` ohne `.json`. Ein vorhandenes `import.json` hat also die ID `import` und bleibt der Standard, wenn `--workflow` entfällt. Für ein Projekt mit `bugfix.json` und `pr-review.json` zeigt der Editor beide Abläufe an. Entwürfe und Lernvorschläge werden je Workflow gespeichert. Einen freien Arbeitsauftrag kannst du mit `--stdin` übergeben, zu einem Issue optional als Zusatz. Für PR-Diff-Gateways dienen `--base-ref` und `--head-ref` als lokale Vergleichsreferenzen. Ein Prüfauftrag ohne Diff-Gateway kann direkt den festgehaltenen Issue-Zielstand verwenden.

Ein Issue-Start nimmt Projekt und Space aus der aufrufenden Projekt-Session. Die Factory liest das Issue samt Beschreibung und verfügbaren Kommentaren über den GitHub-Tracker des Hosts. Sie gleicht die Issue-URL mit dem GitHub-Repository von `origin` ab, holt den Zielbranch und speichert dessen Commit im Lauf. Ohne Branchangabe gilt beim Issue-Start der in CodeAlta konfigurierte Standardbranch. Die Planung bekommt die exakte SHA zur Leseanalyse; der erste Implementierungs-Worktree startet mit `--base` auf dieser SHA. Das setzt Zugriff auf den konfigurierten Git-Remote voraus.

Pro Projekt, Workflow und GitHub-Issue wird ein Lauf registriert. CLI und das Issue-Feld im Canvas verwenden denselben Startpfad. Auch bei paralleler Zustellung enthält die Antwort dieselbe `runId`; `reused: true` bedeutet, dass der ursprüngliche Lauf mit seinem ursprünglichen Ziel zurückgegeben wurde, auch nach Abschluss. Ein bereits einem anderen Space zugeordneter Lauf lässt sich nicht aus diesem Space übernehmen. Freie Arbeitsaufträge ohne Issue starten jeweils einen neuen Lauf.

Das Ergebnis enthält außerdem `open.args` und `open.stdin` für das CodeAlta-Tool. Damit kann der Agent auf Wunsch direkt die Laufansicht im Projekt öffnen. Dieser Stand startet auf Anforderung. Die Verbindung eines GitHub-Label-Ereignisses mit dem Startbefehl ist ein eigener Integrationsschritt. Starts aus Sessions mit gesperrten Untersessions oder mit Toolfreigaben, die der Factory-Worker nicht übernehmen kann, werden abgewiesen.

## Eine Modellfolge mit Elsa ausführen

Im Demo-Projekt den Workflow **modellfolge** wählen, **Lauf starten** anklicken und einen Arbeitsauftrag eingeben, etwa „Schreibe einen kurzen Änderungshinweis für einen reparierten Kaufbutton“. Der erste Modellschritt schreibt einen Entwurf. Der zweite bekommt den Auftrag und den Entwurf und überarbeitet ihn. Unter **Läufe** sind die Sessions und das letzte Ergebnis einsehbar.

Für einen eigenen Ablauf **Start**, einen oder mehrere **Modell-Prompt**-Blöcke und **Fertig** mit den **weiter**-Kanten verbinden. Im Inspektor jedes Prompts stehen die Aufgabe, das Agentenprofil und die Modellwahl. Das Beispiel verwendet das Standardprofil des Hosts. Für eine bestimmte Modellfolge lässt sich pro Schritt ein benanntes Modellprofil auswählen. Alle Schritte desselben Laufs arbeiten im selben Git-Worktree und haben jeweils eine eigene Session.

Das globale Plugin lädt die Elsa-Runtime bei der Aktivierung direkt in CodeAlta Desktop. Elsa bestimmt den nächsten Prompt und hält vor dem Sessionstart einen Bookmark im SQLite-Laufzustand des Projekts fest. Nach einem Plugin-Reload setzt derselbe Desktop aktive Läufe auch bei geschlossenem Canvas fort. Erst die dem erwarteten Turn zugeordnete Antwort gibt den nächsten Schritt frei. Bei einem blockierten Schritt lässt sich die Frage in seiner Session klären und das Ergebnis mit `factory complete` übergeben.

Version 0.10 unterstützt in Elsa lineare Modellfolgen. Abläufe mit Agentenpools, Gateways und Quality Gates verwenden weiterhin die bisherige Ausführung. Beim Verbinden eines Modell-Prompts mit einem solchen Block erklärt die Validierung, welche Blöcke die Modellfolge unterstützt.

## Arbeitspakete mit Spezialisten bearbeiten

Ziehe **Analyse** und **Agentenpool** in den Workflow und verbinde sie. Der Analyseblock hat ein Agentenprofil und einen eigenen Prompt. Im Pool wählst du die verfügbaren Projektprofile aus. Über **Profile für den Pool** kannst du ein Profil auf den Pool ziehen. Im Inspektor eines Poolmitglieds ergänzt du sein Briefing, beispielsweise „Achte bei Importfehlern besonders auf die Tastaturnavigation“. Der gespeicherte Rollenprompt und sein Projekt-Memory gelten weiterhin.

Die Analyse sieht den Graphen und die Besetzung des unmittelbar folgenden Pools. Sie schlägt Pakete mit Aufgabe, erwartetem Ergebnis, Profil, Schreibbedarf und Abhängigkeiten vor. Die Engine prüft die Liste vor dem Start. Sie lehnt unbekannte Profile, fehlende Vorgänger und zyklische Abhängigkeiten ab. Ein eingetragenes Profil ohne zugewiesenes Paket startet keine Session. Mit **Temporäre Spezialisten erlauben** kann die Analyse ein fehlendes Fachgebiet mit einem eigenen Paket beauftragen. Dafür erstellt die Factory eine Lauf-Session mit dem Standardprofil und dem konkreten Auftrag. Sie legt kein zusätzliches Projektprofil an.

Bereite Lesepakete dürfen gleichzeitig laufen. Schreibpakete bearbeiten den gemeinsamen Worktree einzeln, damit ihre Änderungen für die nächsten Pakete und die abschließende Prüfung zusammen vorliegen. Jedes Paket erhält die Ergebnisse seiner Vorgänger. Die Einteilung in Lese- und Schreibarbeit ist Teil des Auftrags; die Session arbeitet mit den normalen Berechtigungen ihres Hosts.

**Paket-Review** kennt drei Einstellungen: **Ohne Review**, **Jedes Paket prüfen** und **Adaptiv nach Paket**. Im adaptiven Modus prüft eine eigene Reviewer-Session jedes Schreibpaket sowie ausdrücklich markierte Lesepakete. Das ist eine Richtlinie dieses Plugins. Sie verwendet das im Pool gewählte Reviewprofil. Bei Nacharbeit bekommt der Spezialist den konkreten Befund. Das Rundenlimit gilt je Paket. Fehler, offene Reviews und blockierte Pakete halten den Pool-Ausgang geschlossen.

Der Pool folgt seiner **weiter**-Kante erst, wenn alle Pakete einschließlich erforderlicher Reviews erledigt sind. Eine leere Paketliste geht sofort weiter. Der nächste Block erhält die Arbeitsergebnisse. Ein deterministisches Quality Gate kann anschließend im gemeinsamen Worktree das integrierte Verhalten testen. Eine weitere Analyse kann mit einem anderen Prompt neue Pakete für einen weiteren Pool vorbereiten oder mit einer Ergebniszusammenfassung enden.

Im [Demo-Workflow Teamarbeit](demo/.alta/factory/workflows/teamarbeit.json) folgen auf die erste Analyse ein Pool mit UI- und Datenspezialist sowie eine Syntaxprüfung und eine abschließende Analyse. Das Demo-Setup kopiert den Workflow und die zugehörigen Agentenprofile ins neue Testprojekt.

## Deterministische Quality Gates

Unter **Ablauf → Quality Gate** konfigurierst du ein ausführbares Programm, die Argumente (eines je Zeile) und das Zeitlimit. Die Factory startet den Prozess direkt. Das Gate hat weder Agentenprofil noch Modell. Beispiele:

| Prüfung | Programm | Argumente in Reihenfolge |
|---|---|---|
| .NET-Formatierung prüfen | `dotnet` | `format`, `--verify-no-changes` |
| Architekturtests ausführen | `dotnet` | `test`, `tests/ArchitectureTests/ArchitectureTests.csproj` |
| Playwright-Suite ausführen | `node` | `node_modules/@playwright/test/cli.js`, `test` |

Pfade mit Leerzeichen gehören als einzelnes Argument in eine Zeile. Programme werden über den PATH des Desktop-Hosts oder einen expliziten Pfad gefunden. Bei einem Tool wie ReSharper InspectCode, das seine Bewertung als Bericht ausgibt, kann ein projektspezifisches Prüfskript die vereinbarten Befunde in einen Exit-Code übersetzen. Abhängigkeiten und benötigte SDKs müssen im Prüf-Checkout verfügbar sein. Der Exit-Code gehört zum gestarteten Vordergrundprozess. Ein Tool sollte die eigentliche Prüfung vor dem Beenden abschließen; bereits abgekoppelte Hintergrundprozesse können weiterlaufen.

Exit-Code 0 führt über **bestanden** weiter. Bei einem anderen Exit-Code hält der Lauf am Gate, sofern die optionale Kante **fehlgeschlagen** kein Ziel hat. Eine verbundene Fehlerkante nutzt das Nacharbeitsbudget des Laufs. Führt sie zu einer Analyse, bekommt diese Programm, Argumente, Exit-Code und die letzten 4000 Zeichen je Ausgabestrom des Gates als Daten. Startfehler, Timeout und Abbruch halten zur Klärung an. Nach der Korrektur startet **Neuen Versuch starten** das Gate erneut. Die Laufdetails enthalten Arbeitsverzeichnis, Argumente, Exit-Code und die letzten 32 KiB je Ausgabestrom.

Ein Gate arbeitet im bereits vorhandenen Worktree des Laufs. Bei festgelegtem Ziel- oder PR-Commit und noch fehlendem Worktree legt die Factory eine eigene Git-Arbeitskopie für den Lauf an. Ohne solchen Zielstand oder Worktree prüft sie den aktuellen Projekt-Checkout. Ein unterbrochener Aufruf ohne Ergebnisbeleg erfordert einen bewussten neuen Versuch. Ein vorhandener **Prüfagent** lässt sich im Editor **in ein Quality Gate umwandeln**. Anschließend das gewünschte Programm und seine Argumente eintragen und den Entwurf speichern.

## Modellprofile für alle Projekte

Unter **Einstellungen → Modellprofile verwalten** legst du benannte Modellprofile an. Ein Profil enthält entweder ein konkretes Modell aus der nach Provider gruppierten Auswahlliste des Hosts oder einen CodeAlta-Tier **quick**, **standard** oder **complex**. Bei einem festen Modell zeigt das Reasoning-Feld die vom Host dafür gemeldeten Stufen sowie **Host-Standard**. Der Tier greift auf die CodeAlta-Konfiguration für den jeweiligen Space und das Projekt zurück. Beim direkten Start einer Session unterstützt CodeAlta 4.5.3 diese drei Tiers. Die native Adaptive-Auswahl mit ihren Kritikern ist über diesen Startbefehl derzeit nicht verfügbar.

Der **Modellstandard des Workflows** gilt für seine Agentenschritte. Klickst du einen Agentenblock an, kannst du unter **Modellwahl des Bausteins** ein anderes Profil wählen. Das funktioniert auch beim Agenten-Gateway und beim Prüfauftrag. Bereits eingetragene direkte Modelle oder Tiers gelten weiter als explizite Schrittwahl. Das **Agentenprofil (Prompt)** steuert unabhängig davon Rolle, Briefing und Memory.

Die Factory speichert Modellprofile in der SQLite-Datei `model-profiles.db` im benutzerweiten Plugin-Datenverzeichnis von CodeAlta. Der Entwurf referenziert Profile über stabile IDs. Ändert sich ein Modell oder benennst du ein Profil um, verwenden alle referenzierenden Workflows beim nächsten Start die neue Einstellung. Jeder Lauf speichert die verwendeten Profilrevisionen. Beim Tier wird die Auswahl des konkreten verfügbaren Modells beim Start der jeweiligen Session weiterhin durch CodeAlta getroffen. Ein fehlendes Profil wird im Editor angezeigt und verhindert einen neuen Start, bis du ein gültiges Profil zuweist.

## Ja/Nein-Gateways

Ziehe **Ja/Nein-Gateway** auf die Fläche und verbinde die Ausgänge **Ja** und **Nein**. Im Inspektor kannst du dem Block einen Namen wie „Playwright nötig?“ geben und die Entscheidungsart wählen.

- **Agent mit Prompt** bewertet deine Frage anhand der PR-Beschreibung im Arbeitsauftrag, des vollständigen Textdiffs und des gewählten Projektprofils samt Memory. Modell oder Tier kannst du für diesen Block einstellen. Eine erfolgreiche Antwort besteht aus `true` oder `false`. Der Lauf speichert den gewählten Ausgang und die Session. Unter **Bei unklarer Antwort** wählst du **Lauf anhalten** (Standard), **Ja-Pfad nehmen** oder **Nein-Pfad nehmen**. Im Playwright-Beispiel startet eine unklare Agentenantwort vorsichtshalber die Tests. Der Verlauf kennzeichnet die Standardroute und zeigt einen Auszug der Antwort. Ein fehlender Diff, ein Providerfehler oder ein unvollständiger bzw. nicht zuordenbarer Bericht halten den Lauf weiterhin an.
- **Dateipfadregel** prüft die Liste der geänderten Pfade gegen ein Glob-Muster pro Zeile, z. B. `frontend/**` und `**/*.css`. Ein Treffer genügt. Umbenennungen berücksichtigen alten und neuen Pfad. Der Verlauf nennt den ersten Treffer. Dieser Modus benötigt keinen Modellaufruf.
- **Prüfagent** führt hinter dem gewünschten Ausgang einen Test über ein Agentenprofil aus. Der Prompt bezeichnet den Test, beispielsweise „Führe die Playwright-Suite aus und melde Exit-Code und Ergebnis“. Ein fehlgeschlagener Test hält am Prüfblock. Ein eigenständiger PR-Prüfauftrag bekommt einen Worktree am festgehaltenen Head-Commit. In einem Implementierungslauf mit vorhandenem Worktree prüft er den dortigen Arbeitsstand.

Beim Start eines solchen Workflows sind **PR-Basis** und **PR-Head** lokal verfügbare Git-Referenzen. Trage beispielsweise `origin/main` und den ausgecheckten PR-Branch ein. Das Plugin fixiert die beiden Commit-IDs beim ersten Vergleich und verwendet den gemeinsamen Vorfahren bis zum PR-Head. Ein gültiger leerer Diff hat keine geänderten Dateien. Fehlt der Vergleich, bleibt der Lauf mit Fehlermeldung stehen. Für einen Agenten muss ein vollständiger UTF-8-Textdiff vorliegen. Binäränderungen oder Ausgaben über 1 MiB sind mit der Pfadregel auswertbar, sofern die Pfadliste selbst ins Limit passt.

Der [Beispielgraph für Playwright](examples/pr-gateway.json) verwendet `factory-decision` für die Entscheidung und ein deterministisches Quality Gate für den Testlauf. Für ein neues Demo-Projekt den Beispielgraphen als `.alta/factory/workflows/import.json` verwenden. Der zu prüfende Checkout muss die gewünschte Testsuite enthalten.

### Eine Entscheidung in der Session besprechen

Wähle am Agenten-Gateway **Bei unklarer Antwort → Lauf anhalten**. Über **In Session besprechen** gelangst du direkt zum zuständigen Agenten. Ihr könnt mehrere Nachrichten austauschen. Sobald ihr euch entschieden habt, kann der Agent über das CodeAlta-MCP-Tool `alta` genau diesen Versuch abschließen:

```text
alta factory decide --attempt <Kennung aus dem Factory-Auftrag> --value true
```

Für den Nein-Pfad verwendet er `--value false`. Die Kennung steht im ursprünglichen Auftrag der Session. Der Host identifiziert die aufrufende Session. Die Factory prüft Projekt, Space, Session und Versuch, protokolliert die explizite Entscheidung und setzt denselben Lauf fort, auch bei geschlossenem Canvas. Eine wiederholte Übermittlung desselben Ergebnisses bestätigt die erste Entscheidung. Ein neuer Versuch, ein bereits genommener Fallback oder eine fremde Session können den alten Schritt nicht nachträglich umleiten.

## Hindernisse in der Agenten-Session klären

Planung, Implementierung, Prüfauftrag, Review und Agenten-Gateway können ihren eigenen Versuch anhalten. Beispiel: Ein Prüfagent findet das benötigte Programm nicht und ruft sein CodeAlta-Tool mit `factory block --attempt <Kennung> --reason "Testwerkzeug fehlt im PATH"` auf. Die Factory hält am Schritt. Über **In Session besprechen** kannst du Rückfragen klären, einen konkreten Pfad nennen oder die Installation im Rahmen deiner üblichen Toolberechtigungen erlauben. Die zugewiesene Session kann dort im bisherigen Worktree weiterarbeiten.

Nach erfolgreicher Klärung meldet der Agent das Ergebnis mit `alta factory complete --attempt <Kennung> --stdin`. Die Standardeingabe enthält das JSON des jeweiligen Schrittformats, für einen Prüfauftrag etwa `{"passed":true,"summary":"Testwerkzeug am angegebenen Pfad ausgeführt, Exit-Code 0."}`. Ein roter Test hält weiter an, ein Plan wartet weiterhin auf die Planfreigabe. Ein Ja/Nein-Gateway verwendet wie bisher `factory decide`. Lauf, Versuch und Session bleiben bei der Fortsetzung erhalten. Wiederholungen eines bestätigten Abschlusses starten den Folgeschritt nur einmal.

## Wissen für künftige Läufe freigeben

Ein geklärter Toolpfad hilft sofort im aktuellen Gespräch. Für die spätere Verwendung kann der Agent über `alta factory propose --attempt <Kennung> --scope step --reason "<Begründung>" --stdin` den vollständigen Ersatztext vorschlagen. Der Workflow-Befehl bietet zwei Ziele:

- **step** gilt für genau den Quellschritt. Bei Prüfauftrag und Agenten-Gateway ist das der konfigurierte Prompt, bei Planung, Implementierung und Review sind es die zusätzlichen Schrittanweisungen.
- **workflow** gilt als gemeinsamer Kontext für die Agentenschritte dieses Workflows, etwa für einen projektweit genutzten Toolpfad.

Unter **Vorschläge** siehst du Quelle, Begründung, bisherigen und vorgeschlagenen Text. **Für künftige Läufe übernehmen** schreibt die geprüfte Änderung in den Workflow-Entwurf. **Ablehnen** verwirft den Vorschlag. Bei zwischenzeitlich geändertem Zielfeld wird ein veralteter Vorschlag nicht übernommen. Ein gestarteter Lauf verwendet weiterhin seinen gespeicherten Graphen. Workflow-Kontext und Schrittanweisungen kannst du auch selbst im Editor pflegen.

## Entwurf, Verlauf und Wiederaufnahme

Im Tab **Workflow** einen Baustein aus der Palette ziehen oder anklicken. Ein Klick auf einen Block öffnet seine Eigenschaften. Eine Verbindung von einem Ausgang zum Eingang des Zielblocks ziehen. Pfeilspitzen zeigen die Richtung, gestrichelte Verbindungen führen zur Überarbeitung zurück. **Blöcke anordnen** sortiert den Entwurf auf der Fläche. Jeder Ausgang hat genau ein Ziel. Eine neue Verbindung am selben Ausgang ersetzt die vorherige. Der Inspektor eines Agentenblocks nimmt Profil und wahlweise Modellreferenz oder Tier auf. Die Graphprüfung zeigt fehlende Profile, unerreichbare Blöcke und ungültige Verbindungen an. Sie sichert die Reihenfolge von Freigabe, Schreibvorgang und Review. Mehrere Blöcke derselben Rolle sind möglich.

**Änderungen speichern** schreibt den ausgewählten Entwurf in seine Workflow-Datei. Unter **Lauf starten** den Arbeitsauftrag eingeben. **Auftrag starten** friert den gerade gezeichneten Graphen und die aufgelösten Profilbriefings samt `.alta/factory/memory/<profil>.md` ein. Die Planfreigabe speichert die konkrete Besetzung für das eine Paket dieses Laufs. Im Ablauf werden die aktiven Host-Profile mit ihren IDs aufgerufen und die eingefrorenen Texte im Auftrag mitgeschickt.

SQLite hält die Lauf-Snapshots und das Übergangsprotokoll in `.alta/factory/state/runs.db`. Ein bedingtes Update auf die erwartete Revision und der zugehörige Protokolleintrag laufen in einer Transaktion. Vor dem Erstellen der Session und vor dem Versenden speichert die Factory den ausstehenden Versuch. Mit `session send --no-wait` wartet sie auf die Übergabe. Danach kann der Agent auch länger als das 45-Sekunden-Limit des einzelnen Host-Aufrufs arbeiten. Fehlt im Beleg die Turn-ID, ordnet die Factory den Turn über die Versuchskennung in der ersten Promptzeile zu und speichert seine ID. Die Factory korreliert den eindeutigen Sessiontitel mit Projekt, Profil und Checkout. Einen Turn prüft sie über Sessionstatus, letzte Turn-ID bzw. Auftragskennung und Abschlussbericht. Die JSON-Antwort muss die aktuelle Versuchskennung enthalten.

Der Worker läuft als öffentliche Plugin-Task mit Standard-Retention. Er endet, sobald alle Läufe auf eine Entscheidung warten oder abgeschlossen sind. Öffnen des Projekt-Canvas, Freigabe und Wiederaufnahme wecken ihn. Nach einem Desktop-Neustart stellt der wiederhergestellte oder erneut geöffnete Tab die Verbindung zum gespeicherten Zustand her. Eine unerwartet beendete Schleife meldet die Laufansicht mit einem Neustartknopf. Bei **Zuordnung prüfen** kann man die Belege erneut abgleichen und bei mehreren passenden Startbelegen die richtige Session auswählen. Ohne belastbaren Beleg für eine ausgebliebene Ausführung wird der Auftrag nicht nochmals versandt.

## Stand der Prüfung

Die automatisierten Tests decken den Planwechsel, zwei gleichzeitige Freigaben, Reviewbefund und Nacharbeit, technische Fehler, veraltete Ergebnisse, das Rundenlimit und die Wiederaufnahme bei verlorenem Start- bzw. Sendebeleg ab. Der Adaptertest spielt gekürzte, anonymisierte JSONL-Vertragsformen durch und prüft die konkreten Argumente einschließlich Projekt, Modell/Tier und Worktree. Die erzeugte Einzeldatei wurde zusätzlich mit dem SDK und Kopien der Builddateien der installierten 4.5.3 als Source-Plugin gebaut.

Der separate Desktop-Test dokumentiert Paketstand, echte Sessions, Reload und Beobachtungen im Canvas. Die native Datei-Review setzt eine Agenten-Session voraus. Die Factory verwendet die revisionsgebundene Freigabe im Canvas. Paket 0.1.1 korreliert einen abgebrochenen Turn über seine ID oder Auftragskennung. Meldet dieser Turn `failed` oder `cancelled`, bietet die Factory einen neuen technischen Versuch an. Das gilt auch, wenn der Hostbericht noch die vorherige erfolgreiche Antwort liefert. Beim ersten Öffnen nach dem Update ordnet das Plugin ältere Läufe ohne gespeicherten Space über ihre Sessionbelege zu. Factory 0.1.1 bestand den vollständigen Desktop-Lauf mit registriertem Hintergrundtask, Nacharbeit und geschlossenem Canvas. Auf 4.5.4 wurden das Laden von 0.1.1, Sessionstart, Worktree, Auftrag und Antwort sowie die automatisierten Vertragstests separat geprüft. [Desktop-Protokoll](docs/desktop-4.5.3.md)

## License

BSD 2-Clause, the license of [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
