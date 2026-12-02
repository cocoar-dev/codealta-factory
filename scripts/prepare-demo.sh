#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 1 || -z "$1" ]]; then
    echo 'Aufruf: scripts/prepare-demo.sh /neuer/pfad/factory-demo' >&2
    exit 2
fi
project="$(cd "$(dirname "$0")/.." && pwd)"
target="$1"
# mkdir without -p also rejects an existing (possibly valuable) project.
mkdir "$target"
cp -R "$project/demo/." "$target/"
git init -q "$target"
echo "Demo eingerichtet: $target"
echo 'Für git worktree benötigt dieses Repository einen ersten Commit (siehe README).'
