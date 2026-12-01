---
title: Software Factory als eigenständiges CodeAlta-Plugin erproben
status: done
created: 2026-12-01
summary: Ein grafisch erstellter Ablauf steuert echte Projektagenten, wartet auf eine menschliche Freigabe und schickt Reviewbefunde zur Nacharbeit zurück. Integrationstests prüfen die öffentlichen Schnittstellen und die Wiederaufnahme nach einem Neustart.
---

# Software Factory als eigenständiges CodeAlta-Plugin

Im Projektmenü öffnest du **Factory**, ziehst Blöcke auf die Fläche und verbindest ihre Ausgänge. Ein Testauftrag soll den gezeichneten Weg tatsächlich durchlaufen. Die technische Abnahme gelingt, wenn du den Host während einer Freigabe neu starten und einen abgelehnten Entwurf in derselben Implementierungs-Session nachbessern lassen kannst.

## Ein Auftrag von Anfang bis Ende

```mermaid
flowchart LR
  S([Start]) --> P[Plan-Agent]
  P --> H{Dein Plan-Review}
  H -->|Ändern| P
  H -->|Freigeben| I[Experte implementiert]
  I --> R{Review-Agent}
  R -->|Nacharbeit mit Befund| I
  R -->|Freigegeben| E([Fertig])
```

Der Plan-Agent schlägt für den Testauftrag ein Paket mit Ziel, Abnahmekriterien, Umsetzungs- und Reviewprofil vor. Im Factory-Tab kannst du die Besetzung ändern, begründet zur Überarbeitung zurückgeben oder die gezeigte Planversion freigeben. Die Implementierung erhält diese Version. Der Reviewer arbeitet in einer eigenen Session und prüft denselben Änderungsstand. Bei Nacharbeit bekommt der Experte Befund und Kriterium in seinem bisherigen Worktree. Am Ende zeigt der Graph die tatsächlich durchlaufenen Kanten, die Reviewrunden und Links zu den Sessions.

**Umfang des Prototyps.** Ein Paket pro Lauf genügt für den ersten Nachweis. Die Profile kommen aus der bestehenden Projektverwaltung. Ein kurzes, versioniertes Markdown-Memory je Profil wird dem Auftrag beigelegt. Ein Eintrag für den Reviewer könnte lauten „Beim Import muss der gewählte Pfad nach einem Fehler erhalten bleiben“. So lässt sich prüfen, ob der passende Reviewer die Erfahrung tatsächlich erhält. Das automatische Lernen und die Pflege von Memory-Vorschlägen bekommen später einen eigenen Entwurf.

## Eigentum und Anbindung

| Baustein | Umsetzung |
|---|---|
| Eigenes Repository | Plugin-Code, Tests, Demo-Projekt und Installationsanleitung gehören in ein eigenständiges Git-Repository. Für den Test das Paket in den projektlokalen Plugin-Ordner des Demo-Projekts kopieren. Desktop in diesem Projekt starten. Als erste Zielversion gilt die hier installierte Version 4.5.3. |
| Grafischer Editor | Projekt-Canvas mit dem vom Host bereitgestellten React Flow und Canvas-RPC. Palette, Kanten mit benannten Ausgängen, Blockeigenschaften und Laufansicht im selben Tab. Ein Agentenblock speichert die Profil-ID und optional Modell oder Tier. Vor dem Start fehlende Profile, unerreichbare Blöcke und unverbundene Pflichtausgänge anzeigen. |
| Definition und Verlauf | Entwurf als versionierte Projektdatei, beispielsweise `.alta/factory/workflows/import.json`. Beim Start Graph und aufgelöste Briefings als Snapshot speichern. Plugin-eigene SQLite-Tabellen halten Projekt, Lauf, Paket, Block, Versuch, Session, Worktree, Reviewentscheidung und ausstehende Aktionen. Änderungen am Entwurf wirken auf neue Läufe. |
| Host-Anbindung | Ein kleiner C#-Adapter bündelt `Services.Alta.InvokeAsync` und die Auswertung der JSONL-Antworten. Projekt explizit mitgeben. Profile über die öffentlichen Prompt-Kommandos auflösen. Implementierung mit `session create --project … --prompt-id … --worktree` starten. Reviewer mit `--worktree-path` auf denselben Worktree setzen und erst nach dem abgeschlossenen Schreibvorgang starten. Aufgaben per `session send` adressieren. |
| Entscheidungen | Menschliche Planfreigaben als Canvas-Aktion gegen die konkrete Planrevision speichern. Die native Datei-Review optional aus der Plan-Agenten-Session anfordern und separat erproben. Das maschinelle Review liefert ein validiertes Ergebnis mit Urteil, Befunden und Versuchskennung. Ein ungültiges oder veraltetes Ergebnis hält den Lauf zur Klärung an. |

Der Ablaufkern besitzt die Übergänge. Vor einem Host-Aufruf speichert er, **welche Aktion für welchen Versuch** ansteht. Sobald der Host antwortet, ordnet er Session bzw. Turn zu. Beim Wiederöffnen oder Neustart gleicht er offene Aktionen über öffentliche Sessionabfragen ab. Bei verlorenem Start- oder Sendebeleg und mehrdeutiger Zuordnung zeigt die Factory „Zuordnung prüfen“ mit den verfügbaren Sessions. Automatisches Wiederholen setzt einen eindeutigen Nachweis voraus, dass die Aktion noch aussteht. Ein konfigurierbares Limit für Nacharbeit führt bei Erreichen zurück zur Person.

## Umsetzungsschritte im Plugin-Repository

- [x] **1. Host-Anbindung zuerst erproben.** Minimales projektlokales Source-Plugin und Demo-Git-Repo mit erstem Commit und drei Profilen anlegen. Aus einem Projekt-Canvas eine Session mit bestimmtem Profil anlegen, Auftrag senden, Ergebnis lesen und einen zweiten Auftrag in dieselbe Session schicken. Hostversion, Antworttypen und Fehlercodes als bereinigte Testdaten festhalten. Pflichtoperationen, für die der Host keinen öffentlichen Weg bietet, mit kleinstem reproduzierbaren Beispiel dokumentieren.
- [x] **2. Ablaufkern bauen.** Zustände, Graphprüfung, Speicherung und Wiederaufnahme mit einem austauschbaren Host-Adapter implementieren. Freigabe, Rückgabe und Abschluss atomar auf die erwartete Revision anwenden. Nacharbeiten von technischen Fehlversuchen unterscheiden.
- [x] **3. Editor anschließen.** Das ausgelieferte Beispiel `canvas-flow` als Referenz für Verschieben, Verbinden und Aktualisierung nutzen. Graph speichern, erneut öffnen und aus der gezeichneten Definition starten. Für Abnahme und Dokumentation eine kleine Beispielfactory mitliefern.
- [x] **4. Durchstich mit echten Sessions.** Profil und Memory laden, Plan prüfen lassen, Implementation und Review im richtigen Checkout starten, Nacharbeit mit Befund zurückführen. Fehlgeschlagene oder abgebrochene Turns über Sessionstatus und Berichte abgleichen. Der Hook `OnAgentRunEndedAsync` meldet reguläre Abschlüsse und reicht allein für diesen Abgleich nicht aus.
- [x] **5. Als externes Plugin abnehmen.** Aus einem frischen Checkout des Plugin-Repos installieren, bauen, laden, aktualisieren und den Demo-Lauf durchführen. Hostversion, Installationsweg, bestätigte Fähigkeiten und verbleibende API-Lücken in der README festhalten. Für eine weitere unterstützte CodeAlta-Version denselben Vertragstest ausführen.

## Tests und Entscheidungskriterien

- [x] **Ablaufkern, automatisiert.** Mit fest vorgegebenen Agentenantworten die Folge Planänderung → Freigabe → Reviewablehnung → Nacharbeit → Erfolg prüfen. Derselbe Implementierer erhält denselben Worktree und genau den zurückgegebenen Befund. Veraltetes Urteil, fehlendes Profil, ungültiges Ergebnis, Rundengrenze und doppelte Freigabe haben jeweils einen prüfbaren End- oder Wartezustand.
- [x] **Speicher und Nebenläufigkeit, automatisiert.** SQLite schließen und neu öffnen. Zwei gleichzeitige Freigaben lösen einen Folgeschritt aus. Verspätete oder doppelte Ereignisse eines früheren Versuchs ändern den aktuellen Lauf nicht. Einen Host simulieren, der `create` bzw. `send` ausführt und dessen Antwort verloren geht. Wiederaufnahme ergibt eine belegte Zuordnung oder einen ausdrücklich ungeklärten Zustand.
- [x] **Host-Vertrag, realer Desktop.** Das Source-Plugin gegen die installierte Version bauen und laden. Ein zweites Projekt bzw. eine andere Session fokussieren und die Factory-Aktion ausführen. Profil, Modell/Tier, Projekt, Worktree und adressierte Session anhand der Hostantworten und der tatsächlich empfangenen Aufträge bestätigen. Abbruch, fehlender Provider und unvollständiges Ergebnis dürfen keinen Erfolg auslösen. Native Review aus Plugin und Agent vergleichend prüfen. Für die Factory-Freigabe reicht der Canvas-Weg.
- [x] **Grafik, echter Canvas.** Blöcke per Drag-and-drop anlegen und verschieben, eine Kante umhängen, speichern, Tab schließen und wieder öffnen. Ein neuer Lauf folgt der geänderten Kante. Ein zuvor gestarteter Lauf behält seinen Snapshot. Status, Ablehnungsgrund und Sessionlink zeigen auf den betroffenen Versuch.
- [x] **Wiederaufnahme, realer Desktop.** Einmal das Plugin bei offener Planfreigabe neu laden, einmal den Testhost nach erfolgter Implementierung neu starten. Nach der Freigabe genau einen Implementierungsauftrag zählen. Im zweiten Fall den bereits vorliegenden Arbeitsstand wiederfinden. Keine doppelte Arbeit auslösen. Die Tests in einem eigenen Testprojekt und bei Neustartversuchen in einer entbehrlichen Desktop-Testumgebung ausführen.
- [x] **Freigabekriterium.** Bestehen die Pflichtfälle auf der Zielversion, ist der Plugin-Weg für den Prototyp bestätigt. Eine fehlende Komfortfunktion wie die native Plan-Review separat ausweisen. Scheitert eine Pflichtfunktion, den konkreten Aufruf, die Hostantwort und die kleinste nötige öffentliche Schnittstelle festhalten, bevor der Editor erweitert wird.

### Prüfstand am 1. Dezember 2026

Die automatisierten Pflichtfälle laufen mit `scripts/verify.sh`. Das projektlokale Source-Paket liegt in `dist/factory.zip`. Das [Desktop-Protokoll](../../docs/desktop-4.5.3.md) hält die getrennte Abnahme des ersten Pakets fest. Der Abschluss der Desktop-Prüfpunkte für Paket 0.1.1 liegt beim Testhost-Verantwortlichen. Eine zweite Hostversion ist offen.

## Ausbau nach dem Durchstich

Zuerst zwei Pakete in getrennten Worktrees und beide Review-Platzierungen testen. **Im Pool** geht eine Ablehnung nur an das betroffene Paket. **Hinter dem Pool** wartet das Review auf alle Pakete und prüft den zusammengeführten Stand. Danach folgen adaptive Reviewer- und Modellwahl, ausführbare Quality Gates mit Rückweg, Dokumentation und PR-Erstellung. Für den PR-Schritt vor jedem Wiederholungsversuch den bereits existierenden PR des Branchs abgleichen.

<details><summary>Grundlagen in CodeAlta</summary>

Die Host-Schnittstellen sind im [Plugin-Handbuch](https://codealta.io/docs/plugins/developers/) und im [Canvas-Handbuch](https://codealta.io/docs/plugins/ui/) beschrieben. Die im Test beobachteten Host-Antworten, Rückkanten und Versionsgrenzen stehen im [Prüfprotokoll](../../docs/desktop-4.5.3.md).

</details>

## Ergebnis der Abnahme

Factory 0.1.1 im eigenständigen Repository erfüllt den vereinbarten Durchlauf auf CodeAlta Desktop 4.5.3. Ein frischer Git-Klon erzeugte bytegleiche Plugin-Dateien. Die fünf automatisierten Testgruppen bestanden auch gegen die Assemblies von 4.5.4. Auf 4.5.4 wurden Laden, Session-Erstellung mit Worktree, Versand und Abschlussbericht separat im Desktop bestätigt.
