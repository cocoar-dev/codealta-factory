---
title: "Build-Pfad auf die installierte CodeAlta-Version umstellen"
kind: problem
status: pending
created: 2026-12-04
summary: "Factory.csproj sucht die CodeAlta-Assemblies unter 4.5.3/net10.0; installiert ist nur 4.5.5-feature50.1 mit net11.0, also findet der Build ohne gesetztes CodeAltaHome seine Referenzen nicht."
---

## Why

`Factory.csproj` Zeile 7 setzt `CodeAltaHome` auf `~/.dotnet/tools/.store/codealta/4.5.3/codealta.osx-arm64/4.5.3/tools/net10.0/osx-arm64`. Unter `~/.dotnet/tools/.store/codealta/` liegt am 4. Dezember 2026 nur `4.5.5-feature50.1`, mit `tools/net11.0`. `CodeAltaHome` ist in der Shell nicht gesetzt. Die Referenzen auf `CodeAlta.Plugins.Abstractions.dll` und `XenoAtom.CommandLine.dll` (Zeilen 15 und 16) zeigen damit ins Leere.

Nicht ausgeführt: der Build selbst. Der Befund beruht auf dem Pfad und dem Verzeichnisinhalt.

## What to do

- Klären, gegen welche CodeAlta-Version das Plugin gebaut werden soll, und ob `net10.0` als Ziel zu den `net11.0`-Assemblies passt.
- Den Standardpfad in `Factory.csproj` anpassen oder die installierte Version suchen lassen.
- README („Bauen und prüfen“) und `scripts/verify.sh` nennen 4.5.3: mit anpassen.

## Where

`Factory.csproj`, `README.md`, `scripts/verify.sh`
