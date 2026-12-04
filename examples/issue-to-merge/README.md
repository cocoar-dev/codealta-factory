# Issue bis Merge

Ein Workflow im Format 2 für den Factory-Service: Aus einem Issue, einem Workitem oder einem Text wird eine gemergte Änderung.

```mermaid
flowchart LR
    start --> triage --> implement --> review
    review -- rework --> implement
    review -- pass --> lint
    lint -- pass --> tests
    lint & tests -- fail --> implement
    tests -- pass --> publish --> merge --> finish[end]
```

Vier Agenten und zwei Kommandos. Die Agenten arbeiten im Worktree des Laufs, die Kommandos laufen dort. Schlägt ein Kommando fehl, bekommt der Implementierer dessen Ausgabe, und der Reviewer prüft erneut.

## Verwenden

Den Ordner nach `.alta/factory/workflows/issue-to-merge/` des Projekts kopieren und im Canvas **Factory Flow** anpassen:

- **`lint` und `tests`** sind für ein Python-Projekt geschrieben. Für ein anderes Projekt die Kommandos ersetzen, etwa durch `pnpm lint` und `pnpm test`, und weitere Kommandos dazwischenhängen.
- **Der Kontext** des Workflows nennt die Regeln für alle Agenten. Hier gehören das Ziel-Repository und die Vorgaben des Projekts hinein.
- **Modellprofile:** Der Workflow nennt keines. Im Canvas ein Standard-Modellprofil wählen oder einzelnen Bausteinen eines geben.

Starten aus einer Session des Projekts:

```text
alta flow start --workflow issue-to-merge --issue 12 --target-branch develop
```

`publish` und `merge` arbeiten mit einem Pull Request, wenn `origin` ein GitHub-Repository ist, und sonst direkt mit dem Branch.
