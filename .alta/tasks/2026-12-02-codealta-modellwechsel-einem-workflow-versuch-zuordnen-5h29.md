---
title: "CodeAlta-Modellwechsel einem Workflow-Versuch zuordnen"
kind: gap
status: pending
created: 2026-12-02
summary: "Bei erschöpfter Providerquote startet CodeAlta einen eigenen Fallback-Turn. Ein Workflow kann dessen Ergebnis heute nur durch Klärung in der Session übernehmen."
---

## Why
Im Desktop-Lauf `ee11a9149d76498cb71bd785cc7585c1` endete der zugewiesene Turn mit `failed`. CodeAlta erstellte einen zweiten Turn mit `provenance=model-fallback` und dem Ergebnis `ELSA-42`. Die Workflow-Ausführung hielt beim belegten Fehler des ursprünglichen Turns.

## What to do
Prüfen, welche stabilen Belege der Host für die Zuordnung eines Fallback-Turns zum ursprünglichen Auftrag bereitstellt. Damit eine Wiederaufnahme nach Providerwechsel ermöglichen und Berichte fremder oder späterer Gesprächs-Turns weiterhin zurückweisen.

## Where
`src/Host.cs` (Observe), Adapter-Fixtures unter `tests/`.
