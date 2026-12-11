# Instructions for agents

## Docs and pictures

- What a user of the Factory sees or writes (a field of `workflow.json`, a block, a command of `alta factory`, a view of
  the canvas) is described in `docs/` in the pull request that changes it, and in the skill
  (`plugin/factory/skills/codealta-factory/SKILL.md`) where an agent that builds workflows needs it.
- A change of what a picture under `docs/img` shows retakes that picture in the same pull request, with
  `./scripts/doc-pictures.py --only <names>`; a new view gets a scene there (see
  [The pictures of the docs](docs/operations.md#the-pictures-of-the-docs)). Commit only the pictures that changed: every
  take differs a little in the times its runs show.

## Commits and pull requests

The notes of a release are generated: one line for each pull request merged since the release before, with its
title, and one for each commit made on `main` without a pull request, with its subject (see
[Release](docs/operations.md#release)). So a title is read by the users of the Factory, and how it starts decides
the section of the notes it stands in:

| The title starts with | Section |
| --- | --- |
| `Breaking Change` | Breaking Changes |
| `Add`, `Improve`, `Fix` or `Update`, then `ci` | Maintenance |
| `Add`, `Improve`, `Fix` or `Update`, then `doc`, `test`, `example`, `accessibility` or `translation` | Documentation, Tests, Examples, Accessibility |
| `Fix`, `Bugfix` | Bug Fixes |
| `Add` | New Features |
| `Enhance`, `Refactor`, `Improve Perf` | Enhancements |
| `Update Depend…`, `Bump <dependency>` | Dependencies |
| anything else | Misc |

- **Write the subject of a commit and the title of a pull request as a plain sentence in the imperative that starts
  with one of these words**, such as `Fix the label of questions written into workflow.json` or
  `Add a note to the cancel of a run`. The body says why.
- **Choose the word for the user of the Factory, not for the diff:** a new field, block, command or view is `Add`;
  something that was wrong is `Fix`; something that works better without being new is `Enhance`.
- **A pull request has one purpose**, since it is one line of the notes. Its commits do not appear there, and still
  follow the same form.
- A pull request with the label `skip-release-notes` is left out of the notes.
- Nothing in the repository holds the version of a release: the tag is the version. `FactoryVersion` in
  `plugin/factory/Contracts.cs` stays `0.0.0-dev`; the release run writes the version of its tag into it.
