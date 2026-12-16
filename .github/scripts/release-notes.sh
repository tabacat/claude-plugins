#!/usr/bin/env bash
# Release notes for the commits from <from-tag> (exclusive) to <to-sha>: Markdown on stdout.
#
#   release-notes.sh <from-tag-or-empty> <to-sha>
#
# For each commit, newest first, the merged PR of the commit is looked up. Its `## Release notes` section gives the
# bullets (each gets the PR link); a PR without the section gives one bullet with its title; a commit without a PR gives
# one bullet with its subject. Each PR is listed once. The notes never fail the release: a failed lookup falls back to
# the commit subject, the error goes to stderr and, when set, to $GITHUB_STEP_SUMMARY.
#
# Needs a full clone with tags and `gh` (GH_TOKEN, GH_REPO).
set -uo pipefail

from=${1:-}
to=${2:?usage: release-notes.sh <from-tag-or-empty> <to-sha>}
max=30

warn() {
  echo "release-notes: $*" >&2
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then echo "- warning: release notes: $*" >> "$GITHUB_STEP_SUMMARY"; fi
}

# The merged PR of a commit as text: the number on line 1, the title on line 2, the body after them; empty when
# there is none. A failed call returns 1.
pr_of_commit() {
  local sha=$1 out
  if out=$(gh api "repos/${GH_REPO:?}/commits/$sha/pulls" \
    --jq '[.[] | select(.merged_at != null)] | first // empty | "\(.number)\n\(.title)\n\(.body // "")"' 2>&1); then
    printf '%s' "$out"
    return 0
  fi
  # The API call failed (a missing permission, a network error): say so, then try the search, which gives the same fields.
  warn "gh api lookup for ${sha:0:7} failed: $out"
  if out2=$(gh pr list --repo "$GH_REPO" --state merged --search "$sha" --json number,title,body \
    --jq 'first // empty | "\(.number)\n\(.title)\n\(.body // "")"' 2>&1); then
    printf '%s' "$out2"
    return 0
  fi
  warn "gh pr list lookup for ${sha:0:7} failed: $out2"
  return 1
}

# The bullets of the section `## Release notes` of a PR body (stdin): up to the next `## ` heading, HTML comments and
# blank lines dropped, `*` bullets turned into `-`.
section_bullets() {
  tr -d '\r' | awk '
    BEGIN { insec = 0; incomment = 0 }
    {
      line = $0
      # HTML comments: one-line ones are cut, a multi-line one is skipped until its end.
      if (incomment) {
        if (index(line, "-->")) { sub(/^.*-->/, "", line); incomment = 0 } else next
      }
      while (match(line, /<!--[^>]*-->/)) line = substr(line, 1, RSTART - 1) substr(line, RSTART + RLENGTH)
      if (index(line, "<!--")) { sub(/<!--.*$/, "", line); incomment = 1 }
      if (line ~ /^##[ \t]+/) {
        head = tolower(line); gsub(/^##[ \t]+|[ \t]+$/, "", head)
        insec = (head == "release notes")
        next
      }
      if (!insec) next
      if (line ~ /^[ \t]*[-*][ \t]+[^ \t]/) {
        sub(/^[ \t]*[-*][ \t]+/, "- ", line)
        sub(/[ \t]+$/, "", line)
        print line
      }
    }'
}

if [ -n "$from" ]; then
  mapfile -t commits < <(git rev-list "$from..$to")
else
  commits=("$to")
fi

echo "## Changes"
echo

seen=" "
count=0
total=${#commits[@]}
for sha in "${commits[@]}"; do
  if [ "$count" -ge "$max" ]; then break; fi
  subject=$(git log -1 --format=%s "$sha")
  pr=""
  if pr=$(pr_of_commit "$sha") && [ -n "$pr" ]; then
    number=$(printf '%s\n' "$pr" | sed -n '1p')
  else
    pr=""
    number=""
  fi
  if [ -n "$number" ]; then
    case "$seen" in *" $number "*) continue ;; esac
    seen="$seen$number "
    bullets=$(printf '%s\n' "$pr" | tail -n +3 | section_bullets)
    if [ -n "$bullets" ]; then
      printf '%s\n' "$bullets" | sed "s/\$/ (#$number)/"
    else
      echo "- $(printf '%s\n' "$pr" | sed -n '2p') (#$number)"
    fi
  else
    echo "- $subject"
  fi
  count=$((count + 1))
done

if [ "$total" -gt "$max" ]; then
  echo "- … and $((total - max)) more commits"
fi
