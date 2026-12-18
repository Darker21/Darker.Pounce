#!/usr/bin/env bash
# Prints the newest passing build that matches a commit on main, so Deploy can use it.
# Build skips changes to the files below, so an earlier build still matches if only they have changed since.
# Usage: .github/find-build.sh <commit>
set -euo pipefail
commit=$1
# Keep the same as paths-ignore in build.yml. If they differ, Deploy may refuse to run, but won't use the wrong build.
not_built=(':(exclude,glob)docs/**' ':(exclude,glob).claude/**' ':(exclude,glob)spikes/**' ':(exclude,glob)*.md')

while read -r run built; do
  if git cat-file -e "$built^{commit}" 2>/dev/null && git diff --quiet "$built" "$commit" -- . "${not_built[@]}"; then
    echo "$run"
    exit 0
  fi
done < <(gh run list --workflow build.yml --branch main --event push --status success --limit 20 \
  --json databaseId,headSha --jq '.[] | "\(.databaseId) \(.headSha)"' | tr -d '\r')

echo "::error::No passing build matches this commit. Wait for Build to pass on main, then try again." >&2
exit 1
