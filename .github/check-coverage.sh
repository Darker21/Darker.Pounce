#!/usr/bin/env bash
# Fails if any project's tests cover too few lines, or if a project has no tests at all.
# Usage: .github/check-coverage.sh <folder with ReportGenerator's Summary.json> <minimum percentage>
set -euo pipefail
summary=$1/Summary.json
minimum=$2
# Only startup code. What it runs is in Pounce.Core, which is checked.
exceptions=' Pounce.PriceChecker Pounce.DatabaseSetup '
failed=0

for folder in src/*/; do
  project=$(basename "$folder")
  if [[ $exceptions == *" $project "* ]]; then
    echo "$project: skipped"
    continue
  fi
  covered=$(jq -r --arg project "$project" '.coverage.assemblies[] | select(.name == $project) | .coverage' "$summary" | tr -d '\r')
  if [ -z "$covered" ] || [ "$covered" = null ]; then
    echo "::error::$project has no test coverage at all."
    failed=1
  elif ! jq -en --argjson covered "$covered" --argjson minimum "$minimum" '$covered >= $minimum' > /dev/null; then
    echo "::error::$project: tests cover $covered% of lines, and the minimum is $minimum%."
    failed=1
  else
    echo "$project: $covered%"
  fi
done
exit "$failed"
