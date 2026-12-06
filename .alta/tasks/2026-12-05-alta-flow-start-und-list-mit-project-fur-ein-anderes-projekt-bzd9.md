---
title: "`alta flow start` und `list` mit --project für ein anderes Projekt"
kind: gap
status: pending
created: 2026-12-05
summary: "Die Befehle start und list nehmen immer das Projekt der aufrufenden Session. Eine Session in codealta-factory kann deshalb keinen Lauf in factory-sandbox starten und braucht eine Hilfssession im Zielprojekt."
---

## Why
`alta flow start --workflow github-issue-fix --issue 1` aus einer Session von codealta-factory scheitert mit „Für einen Start aus einem Issue muss origin auf ein GitHub-Repository zeigen.“: Der Befehl prüft das origin von codealta-factory, nicht das der Sandbox. Das Projekt kommt aus `context.SourceProjectId` ([plugin.cs](plugin/factory-bridge/plugin.cs#L447)); auch eine Adresse `projects/<projekt>/<name>` wählt kein anderes Projekt. Am 2026-12-05 musste der Lauf `59bf8972bca0` über eine eigene Session im Sandbox-Projekt gestartet werden.

## What to do
- `--project <id, slug oder Pfad>` für `start` und `list`, aufgelöst über `alta project show`; ohne die Option bleibt es beim Projekt der Session.
- Die Projektangabe in der Workflow-Adresse `projects/<projekt>/<name>` muss zum gewählten Projekt passen, sonst eine klare Fehlermeldung.

## Where
`plugin/factory-bridge/plugin.cs` (Befehle `start`, `list`, `Run`), Hilfe-Texte und `service/README.md`.
