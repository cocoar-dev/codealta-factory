---
title: "Nullable-Rückgabetypen im SignalARRR-Proxy des Bridge-Vertrags erhalten"
kind: problem
status: pending
created: 2026-12-06
summary: "Der Source-Generator von Cocoar.SignalARRR 6.0.0-beta.2 lässt bei vier Methoden des Vertrags das ? am Rückgabetyp weg (CS8613), so dass der Compiler null-Antworten von ReadSource, PostQuestion, ReadAnswer und GetBlockOutput nicht mehr als möglich kennt."
---

## Why
Jeder Build des Plugins (CodeAlta-Reload und `service/Factory.Bridge.Tests`) meldet vier Warnungen CS8613 aus den generierten Dateien `IFactoryClient.SignalARRRProxy.g.cs` (Zeilen 34, 37, 40) und `IFactoryService.SignalARRRProxy.g.cs` (Zeile 40): Der Proxy implementiert z. B. `Task<RunSource> ReadSource(...)`, das Interface in `plugin/factory-bridge/Contracts.cs` verlangt `Task<RunSource?>`. Genau diese Methoden liefern absichtlich null (Quelle nicht lesbar, Frage offen).

## What to do
- Im Generator von Cocoar.SignalARRR die Nullable-Annotation des Rückgabetyps übernehmen (eigene Bibliothek unter cocoar-dev) und eine Version mit dem Fix einbinden.
- Bis dahin nichts unterdrücken: die Warnung zeigt das echte Problem.

## Where
Cocoar.SignalARRR.SourceGenerator; im Projekt `plugin/factory-bridge/plugin.cs` (`#:package`), `service/Factory.Bridge.Tests/Factory.Bridge.Tests.csproj`, `service/Factory.Service/Factory.Service.csproj`.
