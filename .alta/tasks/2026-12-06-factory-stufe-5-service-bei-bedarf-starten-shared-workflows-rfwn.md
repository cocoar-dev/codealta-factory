---
title: "Factory Stufe 5: Service bei Bedarf starten, shared-Workflows, Timer und Ereignisse"
kind: gap
status: pending
created: 2026-12-06
summary: "Der letzte offene Teil des Fahrplans aus dem Plan zu Stufe 1: Das Plugin startet den Service, wenn er fehlt; Workflows unter shared/… gelten projektübergreifend; Timer und Ereignisse laufen über Elsas Laufzeit."
---

## Why
Die Stufen 1 bis 4 des Fahrplans sind erledigt (Stufe 4: die alte Factory ist entfernt, das Plugin heißt `factory`). Offen ist nur Stufe 5, „Betrieb“. Heute muss der Service von Hand gestartet werden (`dotnet run --project service/Factory.Service`); am 2026-12-06 lief er nicht mehr, und `alta factory` meldete nur „not connected“. Die Adresse `shared/…` ist im Baumpfad schon vorgesehen, aber nicht umgesetzt.

## What to do
- Das Plugin startet den Service, wenn er fehlt, losgelöst von CodeAlta (er soll Plugin-Reload und CodeAlta-Neustart überleben).
- Projektübergreifende Workflows unter `shared/<name>`.
- Timer und Ereignisse über Elsas Laufzeit; dafür Elsas Persistenz statt der eigenen Tabellen prüfen.
- Je Punkt ein eigener Test.

## Where
`plugin/factory/plugin.cs` (Connect), `service/Factory.Service` (Definitions, Engine, Store), README.
