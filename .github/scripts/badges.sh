#!/usr/bin/env bash
# Writes the badges of a run in the branch "badges", which has only them. README.md shows them through shields.io.
# badges.sh <folder with the .json files>. GITHUB_TOKEN needs contents: write.
set -euo pipefail
source=$(cd "$1" && pwd)
work=$(mktemp -d)
cd "$work"
git init -q -b badges
git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
git config "http.$GITHUB_SERVER_URL/.extraheader" "AUTHORIZATION: basic $(printf 'x-access-token:%s' "$GITHUB_TOKEN" | base64 | tr -d '\n')"
git remote add origin "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY"
# Another workflow can write at the same time, so a refused push starts again from the new branch.
for attempt in 1 2 3; do
  if git fetch -q --depth 1 origin badges; then git reset -q --hard FETCH_HEAD; fi
  cp "$source"/*.json .
  git add -A
  if git rev-parse -q --verify HEAD > /dev/null && git diff --cached --quiet; then exit 0; fi
  git commit -q -m "Update the badges for $GITHUB_SHA"
  if git push -q origin badges; then exit 0; fi
  sleep $((attempt * 5))
done
exit 1
