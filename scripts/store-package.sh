#!/usr/bin/env bash
# Stores the finished package on the branch "package" and names it by its fingerprints in package.sha256, which the trial checks.
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d)
git worktree add -q --detach "$work" && cd "$work"
git fetch -q origin package 2>/dev/null && git checkout -q -B package FETCH_HEAD || git checkout -q --orphan package
git rm -rqf . >/dev/null 2>&1 || true
cp -r "$OLDPWD/out/to-pc/." . && printf '* -text\n' > .gitattributes
git add -A && git commit -qm "Package ${1:-}" && git push -q origin package
cd "$OLDPWD" && git worktree remove --force "$work" && git branch -D package -q
cp out/to-pc.sha256 package.sha256
