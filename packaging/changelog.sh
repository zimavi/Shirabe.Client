#!/usr/bin/env bash
# Prints a Markdown changelog of the Conventional Commits in a git range: breaking changes, feat, fix and perf.
# Everything else (other types, merges, subjects without a type) is left out; prints nothing if nothing is left.
# Usage: changelog.sh <range>, e.g. v0.2.0..HEAD
set -euo pipefail

subject_pattern='^([A-Za-z]+)(\(([^)]+)\))?(!)?: +(.+)$'
footer_pattern=$'(^|\n)BREAKING[ -]CHANGE: +(.+)'
breaking='' features='' fixes='' performance=''

# git log runs in a process substitution, whose failure set -e does not see: check the range first.
git rev-list --quiet "$1" --

while IFS= read -r -d '' commit; do
  IFS=$'\x1f' read -r -d '' hash subject body <<< "$commit" || true
  [[ $subject =~ $subject_pattern ]] || continue
  type=${BASH_REMATCH[1],,} scope=${BASH_REMATCH[3]} bang=${BASH_REMATCH[4]} text=${BASH_REMATCH[5]}
  entry="- ${scope:+**$scope:** }$text ($hash)"$'\n'

  if [[ $body =~ $footer_pattern ]]; then
    note=${BASH_REMATCH[2]%%$'\n\n'*} # the footer's first paragraph
    note=${note%%$'\n'}
    breaking+="$entry  ${note//$'\n'/ }"$'\n'
  elif [[ -n $bang ]]; then
    breaking+=$entry
  else
    case $type in
      feat) features+=$entry ;;
      fix) fixes+=$entry ;;
      perf) performance+=$entry ;;
    esac
  fi
done < <(git log --no-merges -z --format='%h%x1f%s%x1f%b' "$1" --)

section() { [[ -z $2 ]] || printf '## %s\n\n%s\n' "$1" "$2"; }
section "Breaking changes" "$breaking"
section "Features" "$features"
section "Bug fixes" "$fixes"
section "Performance" "$performance"
