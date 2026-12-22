# Persisted flat subflows

`runs.sqlite` was written by the Factory service before the execution-state split, with database schema 16 and Elsa 3.10.3. Tests copy it before opening it; they do not generate or update it. The three `workflow.json` files are the inputs used to capture both runs with the production workflow loader.

| Run | Format | Saved state |
| --- | --- | --- |
| `0e0ebc5c40a5` | 2 | Blocked: `gates.verify` failed after its command result was recorded; `gates.review` has a live Elsa bookmark for a human decision. |
| `6432d19485bf` | 3 | Finished: `gates.verify` passed, and the decision for `gates.review` includes the actor and note. |

The capture used a test-only block runner. It recorded a synthetic successful command result (`persisted result`) through the service's call recorder, then reported the interruption for the first run and the command success and human decision for the second. There are no provider sessions, actual commands, worktrees, external sources, or real project paths in the database. The portable placeholder project path deliberately contains no workflow files.
