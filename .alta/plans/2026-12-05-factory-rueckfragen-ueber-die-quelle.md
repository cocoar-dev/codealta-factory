---
title: Rückfragen eines Laufs über seine Quelle
status: done
created: 2026-12-05
summary: Fragt ein Agent in einem Lauf aus einem GitHub-Issue nach, steht die Frage als Kommentar mit dem Label needs-info am Issue. Wer das Label entfernt, setzt den geparkten Lauf fort, und der Agent bekommt die Antworten, auch wenn seine Session nicht mehr existiert.
---

# Rückfragen eines Laufs über seine Quelle

Heute steht eine Rückfrage nur in der Agenten-Session. Wer mit GitHub-Issues arbeitet, sieht sie dort nicht. Ist die Session weg, kommt die Antwort nie an, und ein neuer Lauf stellt dieselbe Frage noch einmal.

Danach gilt für einen Lauf aus einem Issue: Die Frage steht als Kommentar am Issue, das Label `needs-info` zeigt, dass der Lauf wartet. Wer antwortet und das Label entfernt, setzt **denselben** Lauf fort: gleicher Worktree, gleiche Session, die Antworten als nächster Turn. Gibt es die Session nicht mehr, bekommt eine neue den ganzen Verlauf, und frühere Fragen samt Antworten gelten auch für einen späteren Lauf zum selben Issue.

## Was sich ändert

Der Agenten-Block bleibt, wie er ist: Antwortet der Agent ohne Ergebnis-Block, fragt er, und der Lauf parkt mit Status `asking`. Neu ist ein **Kanal**, den die Quelle des Laufs bestimmt: Er stellt die Frage und erkennt die Antwort. Der Service kennt nur den Kanal, nicht GitHub.

| Quelle | Frage | Antwort erkannt an | Wer |
| --- | --- | --- | --- |
| GitHub-Issue | Kommentar mit Marker, Label `needs-info` | Label entfernt, oder ein Kommentar `/factory continue` | Plugin, mit `gh api` |
| Workitem, Freitext | in der Session, mit Hinweis von CodeAlta (wie heute) | nächster Turn der Session | Plugin (wie heute) |

Für Workitems gibt es keinen Kanal: `alta task` kann nichts kommentieren. Weitere Tracker (Azure DevOps, Jira) kommen als weitere Kanäle dazu.

```mermaid
sequenceDiagram
  participant A as Agent (Session)
  participant S as Factory-Service
  participant P as Plugin
  participant G as GitHub-Issue
  A->>S: Antwort ohne Ergebnis = Frage
  S->>P: PostQuestion(Quelle, Frage)
  P->>G: Kommentar mit Marker, Label needs-info
  Note over S: Block asking, Lauf geparkt
  loop alle 3 Minuten, nur geparkte Läufe
    S->>P: ReadAnswer(Frage)
    P->>G: Labels und Kommentare seit der Frage
  end
  P-->>S: beantwortet: neue Quelle, Antworten
  S->>P: Anfrage mit Reply (und neuem Prompt)
  alt Session lebt
    P->>A: Antworten als nächster Turn
  else Session weg
    P->>A: neue Session, ganzer Verlauf im Prompt
  end
  A->>S: Ergebnis, der Lauf geht weiter
```

### Frage am Issue

Der Kommentar trägt einen unsichtbaren Marker, damit Factory, Agent und ein späterer Lauf ihn erkennen. Er ist in der Sprache des Laufs geschrieben:

```markdown
<!-- factory:question run=1b17aabd761b block=triage -->
**Rückfrage der Factory** (Lauf `1b17aabd761b`, Schritt `triage`)

<die Frage des Agenten>

Antworte in einem Kommentar und entferne danach das Label `needs-info`, oder schreib `/factory continue`.

_Diese Frage stellt [CodeAlta](https://codealta.io)._
```

Das Label legt GitHub selbst an, wenn es fehlt. Weil der Agent und die Person oft dasselbe GitHub-Konto benutzen, erkennt der Kanal eigene Kommentare am Marker, nicht am Autor.

### Antwort erkennen

Der Service fragt **nur bei geparkten Läufen** mit Issue-Kanal nach, alle 3 Minuten (`Factory:QuestionPoll`, in Tests kürzer). Der lokale Service bekommt keine Webhooks. Beantwortet ist die Frage, wenn das Label fehlt oder ein Kommentar nach der Frage auf einer eigenen Zeile `/factory continue` hat. Die Antwort sind alle Kommentare nach der Frage ohne Marker. Bei `/factory continue` entfernt der Kanal das Label selbst.

### Fortsetzen

Beim Fortsetzen liest der Kanal das Issue ebenso ganz neu (Text, alle Kommentare mit Autor und Datum, Labels). Der Service speichert diese Quelle im Lauf (`RunRow.Source`) und baut den Prompt des Blocks neu. An die wartende Anfrage hängt er zwei Dinge (`AgentRequest` bekommt `Reply`):

- **`Reply`**: nur die Antworten, für eine Session, die noch lebt.
- **`Prompt`**: der ganze Auftrag mit der neuen Quelle, also mit der Frage am Marker und den Antworten, für eine Session, die neu angelegt werden muss.

```csharp
public sealed record AgentRequest(string Id, /* … wie bisher … */ string? After, string? Reply = null);
```

Das Plugin schickt `Reply` genau einmal in die Session. Erkannt wird das an der ersten Zeile `Factory <id> reply <after>`, so wie heute der Prompt an `Factory <id>`. Findet es die Session nicht mehr, legt es wie heute eine neue an und schickt den neuen `Prompt`. Eine Session, die verschwindet, während der Lauf wartet, meldet das Plugin nicht als Fehler. Es beendet nur das Beobachten, und die Antwort legt sie später neu an.

### Was jeder Agent über das Issue erfährt

Issue und **alle** Kommentare werden bei jedem Start gelesen. Das passiert beim Start des Laufs (wie heute über `alta issue show`) und künftig zusätzlich vor **jedem Agenten-Block** über den Kanal (`ReadSource`). So sieht auch `review` oder `publish` einen Kommentar, der erst während des Laufs kam. Die neue Quelle wird im Lauf gespeichert. Ist das Issue gerade nicht lesbar, etwa ohne Netz, nimmt der Block die gespeicherte Quelle und vermerkt das im Lauf.

Neu ist außerdem ein Satz in `AgentModule.Prompt`, der für jeden Lauf aus einem Issue gilt:

> Fragen der Factory in den Kommentaren (am Marker `factory:question`) und die Antworten darauf gelten. Frag nur, was danach noch offen ist.

Damit fragt auch ein neuer Lauf zum selben Issue, etwa nach einem Abbruch, nicht noch einmal.

### Antwort in der Session

Antwortet die Person trotz Issue-Kanal direkt in der Session, geht der Lauf wie heute weiter. Der Kanal entfernt dann das Label und schreibt die Antwort als Kommentar ans Issue. So bleibt der Verlauf vollständig, und ein späterer Lauf sieht sie.

### Neustart und alte Läufe

Der Zustand des Aufrufs `agent.work` speichert heute die Turn-ID der Frage. Künftig enthält er auch, wo die Frage steht (Kommentar-ID und Zeit). Nach einem Neustart wird die Frage deshalb nicht noch einmal gestellt, und das Nachfragen geht weiter. Ein Lauf, der schon vor dieser Änderung wartet, etwa `1b17aabd761b`, hat noch keinen Kanal-Eintrag. Er stellt seine gespeicherte Frage (`BlockRow.Question`) beim nächsten Start einmal ans Issue.

### Laufansicht

Ein wartender Block nennt im Canvas, wo die Frage steht, mit Link zum Kommentar: „Frage in Issue #2“. In der Session steht sie weiterhin.

## Schritte

- [x] 1. Verträge in [Contracts.cs](plugin/factory-bridge/Contracts.cs): `AgentRequest.Reply`; `SourceQuestion(Kind, Url, CommentId, AskedAt)`; `SourceAnswer(RunSource Source, string[] Replies)`; in `IFactoryClient` die Aufrufe `Task<RunSource?> ReadSource(RunSource source)` (null: nicht lesbar), `Task<SourceQuestion?> PostQuestion(RunSource source, string runId, string block, string question, string language)`, `Task<SourceAnswer?> ReadAnswer(RunSource source, SourceQuestion question)` (null: noch offen) und `Task SettleQuestion(RunSource source, SourceQuestion question, string? answeredInSession)`. `BlockInfo` bekommt `QuestionUrl`.
- [x] 2. `IClientTransport` und `AgentGateway` ([Bridge.cs](service/Factory.Service/Bridge.cs)): die vier Aufrufe an die CodeAlta des Laufs, null, wenn sie nicht verbunden ist. `AgentGateway.Resend(request)` ersetzt die offene Anfrage, ohne auf eine neue zu warten, und schickt sie.
- [x] 3. `AgentModule.Work` ([Modules.cs](service/Factory.Service/Modules.cs)): vor dem Prompt die Quelle über `ReadSource` neu lesen und speichern (`IBlockResults.Source`); misslingt das, die gespeicherte nehmen und es vermerken. Nach einer Frage den Kanal fragen (nur Quelle `issue`). Den Ort der Frage im Zustand des Aufrufs speichern (JSON statt der bloßen Turn-ID, die alte Form wird weiter gelesen) und `BlockRow.QuestionUrl` setzen. Danach auf den nächsten Turn **oder** eine Antwort aus dem Kanal warten. Kommt die Antwort, die Quelle speichern (`IBlockResults.Source`), den Prompt neu bauen und `Resend` mit `Reply` aufrufen. Kommt der Turn zuerst, `SettleQuestion` mit der Antwort aus der Session.
- [x] 4. Den Satz zu früheren Fragen in `AgentModule.Prompt`, in beiden Sprachen.
- [x] 5. Alte wartende Läufe: Fehlt der Kanal-Eintrag, wird `BlockRow.Question` beim Start einmal gestellt.
- [x] 6. Store ([Store.cs](service/Factory.Service/Store.cs)): Spalte `QuestionUrl` an `blocks`, als weiterer Eintrag in `Upgrades`. Der Abstand des Nachfragens kommt aus der Konfiguration (`Factory:QuestionPoll`, Vorgabe 3 Minuten).
- [x] 7. Kanal im Plugin ([plugin.cs](plugin/factory-bridge/plugin.cs)): `ReadSource` (wie `Source()` beim Start, für ein Issue mit allen Kommentaren), `PostQuestion` (`gh api repos/<o>/<r>/issues/<n>/comments`, dann Label hinzufügen), `ReadAnswer` (Issue und alle Kommentare über `gh api --paginate`, Regeln wie oben), `SettleQuestion` (Label entfernen, Antwort als Kommentar). Das Repository kommt aus der URL der Quelle. `Source()` liefert Kommentare künftig als „Autor, Datum: Text“.
- [x] 8. `RunAgent` im Plugin: `Reply` einmal senden (Marker `Factory <id> reply <after>`). Eine fehlende Session beim Warten beendet das Beobachten ohne Fehler. Vorher den genauen Fehlercode von `alta session status` für eine gelöschte Session nachsehen.
- [x] 9. Canvas ([flow.js](plugin/factory-bridge/ui/flow.js)): „Frage in Issue #n“ mit Link beim wartenden Schritt. Texte in `i18n.js`.
- [x] 10. Tests in `AgentTests.cs` mit einem Kanal in `FakeCodeAlta`:
  - Eine Frage wird genau einmal gestellt, auch nach einem Neustart.
  - Eine Antwort aus dem Kanal setzt den Block fort, und die gespeicherte Quelle ist neu.
  - `Reply` geht an dieselbe Session.
  - Ist die Session weg, enthält der Prompt der neuen Session Frage und Antwort.
  - Eine Antwort in der Session ruft `SettleQuestion` auf.
  - Vor jedem Agenten-Block wird die Quelle neu gelesen: Ein Kommentar, der nach dem Start dazukommt, steht im Prompt des nächsten Blocks.
  - Ist die Quelle nicht lesbar, nimmt der Block die gespeicherte.
  - Bei Freitext gibt es keinen Kanal.
  - Ein alter wartender Lauf stellt seine Frage einmal.
- [x] 11. Doku: Abschnitt „Rückfragen“ in [service/README.md](service/README.md), Prüfprotokoll in `docs/desktop-4.5.5-service.md`.

## Wie es geprüft wird

- [x] `dotnet test service/Factory.slnx` ist grün, mit den Tests aus Schritt 10.
- [x] Echter Lauf `1b17aabd761b` (Issue #2 der Sandbox):
  - Nach dem Neustart des Service steht die Frage als Kommentar mit Marker an Issue #2, mit dem Label `needs-info`.
  - Nach einer Antwort auf GitHub und dem Entfernen des Labels geht `triage` binnen weniger Minuten weiter, in derselben Session.
  - Der Lauf läuft bis zum Merge, und der Bericht nennt die Antwort.
- [x] Gelöschte Session: In einem zweiten Lauf mit Rückfrage die Session von `triage` in CodeAlta löschen und dann auf GitHub antworten. Eine neue Session entsteht, ihr Prompt enthält Frage und Antwort, und sie fragt nicht noch einmal.
- [x] `/factory continue` statt Label: Der Lauf geht weiter, das Label ist danach weg.
- [x] Neuer Lauf zum selben Issue nach einem Abbruch: Er stellt die beantwortete Frage nicht erneut.
- [x] Ein Kommentar, der während eines Laufs ans Issue kommt, steht im Prompt des nächsten Agenten-Blocks (etwa `review`).

## Entscheidungen

| Entscheidung | Wahl | Warum |
| --- | --- | --- |
| Fortsetzen statt neu starten | Derselbe Lauf, derselbe Worktree, dieselbe Session, wenn es sie gibt | Der Agent behält, was er schon gelesen hat |
| Auslöser | Label entfernt oder `/factory continue`, nicht jeder Kommentar | Ein Mensch sagt ausdrücklich „fertig beantwortet“; „+1“ oder halbe Antworten lösen nichts aus |
| Wie die Antwort ankommt | Der Service fragt geparkte Läufe alle 3 Minuten ab | Der Service läuft lokal, Webhooks erreichen ihn nicht |
| Wo GitHub vorkommt | Nur im Kanal des Plugins | Der Service kennt nur Frage stellen und Antwort lesen; weitere Tracker sind weitere Kanäle |
| Eigene Kommentare | Am Marker erkannt, nicht am Autor | Agent und Person benutzen oft dasselbe Konto |
| Antwort in der Session | Wird als Kommentar ans Issue geschrieben | Ein späterer Lauf soll sie in den Kommentaren finden |
| Wann das Issue gelesen wird | Beim Start des Laufs, vor jedem Agenten-Block und beim Fortsetzen, jedes Mal mit allen Kommentaren | Jeder Agent arbeitet mit dem aktuellen Stand des Issues |
| Name des Labels (vom User entschieden) | Fest `needs-info` | Ein Name für alle Workflows |
| Abstand des Nachfragens (vom User entschieden) | Alle 3 Minuten | Schnell genug, ohne GitHub zu belasten |
| Workitems (vom User entschieden) | Wie heute in der Session, ohne Kanal | `alta task` kann ein Workitem nicht kommentieren |

## Risiken

- **`gh` fehlt oder ist nicht angemeldet:** Dann scheitert `PostQuestion`. Der Block fällt auf die Session zurück, wie heute, und der Grund steht im Lauf.
- **Ein Lauf wartet lange:** Ein geparkter Lauf hält seinen Worktree. Das ist gewollt. „Lauf abbrechen“ räumt ihn wie heute nicht ab, sondern nennt ihn.

## Nicht enthalten

- Läufe aus GitHub starten, etwa wenn jemand ein Label `factory` setzt. Das ist ein späterer, eigener Schritt mit derselben Technik.
- Kanäle für Azure DevOps, Jira oder Workitems.
- Webhooks oder ein öffentlich erreichbarer Service.

<details><summary>Grundlagen aus dem Code</summary>

- `AgentModule.Work` stellt eine Frage fest, wenn die Antwort keinen Ergebnis-Block hat. Es speichert die Turn-ID der Frage im Zustand des Aufrufs (`block.CallState`), setzt `Asking` und meldet `Notify`. Dann wartet es mit derselben Anfrage-ID auf den Turn nach `After`. Nach einem Neustart nimmt es denselben Zustand auf.
- Das Plugin findet eine Session an ihrem Titel und schickt den Prompt nur, wenn noch kein Turn mit `Factory <id>` beginnt. Findet es keine Session, legt es eine an. Wird ein Turn nicht gefunden, endet das Beobachten heute mit einem Fehler, und der Block scheitert.
- `RunSource` hat schon `Comments`, gelesen beim Start über `alta issue show`. `alta issue` kann nur lesen, Kommentare und Labels gehen über `gh`.
- `IClientTransport` sendet heute nur in eine Richtung. SignalARRR kann Aufrufe an den Client mit Rückgabewert, so wie `StartAgent` schon heute awaited wird.

</details>

## Umsetzung

Umgesetzt im Branch `alta/breezy-coriander-h68f`. Abweichungen: Der Service wartet mit `ReadSource` und `PostQuestion`, bis die CodeAlta des Laufs verbunden ist (nach einem Neustart kam die Frage sonst zu früh). `AgentTurn` bringt den Prompt des Turns mit, damit eine Antwort in der Session ans Issue geht. Die echte Prüfung fand einen Fehler im Plugin (eine gelöschte Session ließ den Baustein scheitern); er ist behoben, das Protokoll steht in `docs/desktop-4.5.5-service.md`.
