---
title: "Fehlerbeleg des Quality Gates an die Nachanalyse übergeben"
kind: problem
status: pending
created: 2026-12-03
summary: "Bei einer Fehlerkante zurück zur Analyse sieht der Agent das fehlgeschlagene Kommando und seine Ausgabe nicht, obwohl beides im Lauf gespeichert ist."
---

## Why
Im Lauf zu cocoar-ui-vue#122 meldete die Triage nach pnpm test, sie müsse das betroffene Gate erraten. In der gespeicherten Gate-Ausgabe standen zwei konkrete WebKit-Navigationstimeouts.

## What to do
Den Beleg der auslösenden Fehlerkante über Knoten und Versuch zuordnen und der Analyse Kommando, Exit-Code und begrenzte Diagnoseausgabe als Daten mitgeben. Regressionstest mit Fehlerkante und erneuter Analyse.

## Where
src/Engine.cs (Prompt für analysis), src/QualityGate.cs (persistierter Gate-Beleg).
