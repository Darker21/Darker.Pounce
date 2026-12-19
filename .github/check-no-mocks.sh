#!/usr/bin/env bash
# Fails if anything meant only for local development is in the files about to be deployed.
# Usage: .github/check-no-mocks.sh <publish folder>
set -euo pipefail
folder=$1
mocks='localhost:8090|mock-oauth2-server|pounce\.example'
found=0

for part in api database-setup price-checker web; do
  if [ -z "$(ls -A "$folder/$part" 2>/dev/null)" ]; then
    echo "::error::$folder/$part is missing or empty, so it can't be checked."
    exit 1
  fi
done

while IFS= read -r file; do
  echo "::error::Local settings would be deployed: $file"
  found=1
done < <(find "$folder" \( -name 'appsettings.Development.json' -o -path '*/wwwroot/settings.json*' \))

# Compiled .NET code stores text with a zero byte after each letter, so remove those before searching.
while IFS= read -r file; do
  if tr -d '\000' < "$file" | grep -aqE "$mocks"; then
    echo "::error::Mentions the mock login server: $file"
    found=1
  fi
done < <(find "$folder" -type f \( -name '*.json' -o -name '*.html' -o -name '*.js' -o -name 'Pounce.*.dll' -o -name 'Pounce.*.wasm' \))

[ "$found" -eq 0 ] && echo "No local development settings found."
exit "$found"
