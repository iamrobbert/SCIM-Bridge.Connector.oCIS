#!/usr/bin/env bash
# Reads commit subjects from stdin, one per line, and fails if any is not a Conventional Commit.
set -euo pipefail
pattern='^(feat|fix|perf|refactor|docs|test|build|ci|chore|style|revert)(\([a-zA-Z0-9._/-]+\))?!?: [^ ].*$'
failed=0
while IFS= read -r subject; do
  if [[ ! $subject =~ $pattern ]]; then
    echo "Not a Conventional Commit: $subject"
    failed=1
  fi
done
if (( failed )); then
  echo "Expected: type(optional scope): description, for example 'feat(core): support sorting'. See https://www.conventionalcommits.org."
fi
exit "$failed"
