#!/usr/bin/env bash
# Prints the Markdown changelog of a git range: its Conventional Commits (breaking changes, feat, fix and perf, each
# section ordered by scope), then the languages whose translations changed. Other commits (other types, merges,
# subjects without a type) are left out; prints nothing if there is nothing to report.
# Usage: changelog.sh [--plain] <range>, e.g. v0.2.0..HEAD; a single revision means its whole history.
# --plain is for the app's "What's new": only the text, without Markdown emphasis, links, emoji or translations.
# Commit links point at the repository GitHub Actions names, or this project's own when run elsewhere.
set -euo pipefail

plain=''
if [[ ${1:-} == --plain ]]; then plain=1; shift; fi

commit_url=${GITHUB_SERVER_URL:-https://github.com}/${GITHUB_REPOSITORY:-zimavi/Shirabe.Client}/commit
resources=Shirabe.Client/Resources
subject_pattern='^([A-Za-z]+)(\(([^)]+)\))?(!)?: +(.+)$'
footer_pattern=$'(^|\n)BREAKING[ -]CHANGE: +(.+)'
code_pattern='^([^`]*)(`[^`]*`)(.*)$'
breaking='' features='' fixes='' performance=''

# Sets $escaped to $1 with "<" made literal, or GitHub drops the likes of List<T> as an HTML tag. Code spans stay as is.
escape() {
  local rest=$1
  if [[ -n $plain ]]; then escaped=$1; return; fi
  escaped=''
  while [[ $rest =~ $code_pattern ]]; do
    escaped+=${BASH_REMATCH[1]//</'&lt;'}${BASH_REMATCH[2]}
    rest=${BASH_REMATCH[3]}
  done
  escaped+=${rest//</'&lt;'}
}

# git log runs in a process substitution, whose failure set -e does not see: check the range first.
git rev-list --quiet "$1" --

while IFS= read -r -d '' commit; do
  IFS=$'\x1f' read -r -d '' hash full_hash subject body <<< "$commit" || true
  [[ $subject =~ $subject_pattern ]] || continue
  type=${BASH_REMATCH[1],,} scope=${BASH_REMATCH[3]} bang=${BASH_REMATCH[4]} text=${BASH_REMATCH[5]}
  escape "$text"
  # One line per entry: the sort key (scoped entries first, by scope), a separator, the Markdown.
  if [[ -n $scope ]]; then key=0$scope; else key=1; fi
  if [[ -n $plain ]]; then
    entry="$key"$'\x1f'"- ${scope:+$scope: }$escaped"
  else
    entry="$key"$'\x1f'"- ${scope:+**$scope:** }$escaped ([\`$hash\`]($commit_url/$full_hash))"
  fi

  if [[ $body =~ $footer_pattern ]]; then
    note=${BASH_REMATCH[2]%%$'\n\n'*} # the footer's first paragraph
    note=${note%%$'\n'}
    escape "${note//$'\n'/ }"
    breaking+="$entry"$'\x1e'"  $escaped"$'\n' # \x1e becomes a line break after sorting
  elif [[ -n $bang ]]; then
    breaking+=$entry$'\n'
  else
    case $type in
      feat) features+=$entry$'\n' ;;
      fix) fixes+=$entry$'\n' ;;
      perf) performance+=$entry$'\n' ;;
    esac
  fi
done < <(git log --no-merges -z --format='%h%x1f%H%x1f%s%x1f%b' "$1" --)

section() {
  [[ -n $2 ]] || return 0
  local title=$1
  [[ -z $plain ]] || title=${title#* } # without the emoji
  printf '## %s\n\n' "$title"
  # -s keeps the newest first within a scope.
  printf '%s' "$2" | LC_ALL=C sort -s -f -t $'\x1f' -k1,1 | cut -d $'\x1f' -f2- | tr '\036' '\n'
  echo
}

# "key<tab>text" for every non-empty string of a resource file at a revision; nothing if the file is not there.
strings() {
  { git show "$1:$2" 2> /dev/null || true; } | tr -d '\r' | awk -v RS='</data>' '
    match($0, /<data name="[^"]*"/) {
      name = substr($0, RSTART + 12, RLENGTH - 13)
      if (match($0, /<value>[^<]+<\/value>/)) {
        text = substr($0, RSTART + 7, RLENGTH - 15)
        gsub(/[\n\t]/, " ", text)
        print name "\t" text
      }
    }'
}

language() {
  case $1 in
    de-DE) echo "German" ;;
    es-ES) echo "Spanish" ;;
    fr-FR) echo "French" ;;
    ja-JP) echo "Japanese" ;;
    pt-BR) echo "Portuguese (Brazil)" ;;
    uk-UA) echo "Ukrainian" ;;
    zh-CN) echo "Chinese (Simplified)" ;;
    *) echo "$1" ;;
  esac
}

# A table row per language with new or updated strings. The percentage is counted as in the app (Loc.Completeness):
# the share of the English texts that have a translation, rounded down.
translation_rows() {
  local from='' to=$1 file code counts new updated percent
  if [[ $1 == *..* ]]; then from=${1%%..*} to=${1##*..}; fi
  to=${to:-HEAD}
  for file in $(git ls-tree --full-tree --name-only "$to" "$resources/"); do
    [[ $file == "$resources"/Strings.*.resx ]] || continue
    counts=$(awk -F '\t' '
      FILENAME == ARGV[1] { english[$1]; total++; next }
      FILENAME == ARGV[2] { old[$1] = $2; next }
      $1 in english { translated++; if (!($1 in old)) new++; else if (old[$1] != $2) updated++ }
      END { if (new + updated) print new + 0, updated + 0, int(translated * 100 / total) }
    ' <(strings "$to" "$resources/Strings.resx") <(if [[ -n $from ]]; then strings "$from" "$file"; fi) \
      <(strings "$to" "$file"))
    [[ -n $counts ]] || continue
    read -r new updated percent <<< "$counts"
    code=${file##*/Strings.}
    code=${code%.resx}
    echo "| $(language "$code") | $new | $updated | $percent% |"
  done
}

section "💥 Breaking changes" "$breaking"
section "✨ Features" "$features"
section "🐛 Bug fixes" "$fixes"
section "⚡ Performance" "$performance"

[[ -z $plain ]] || exit 0

rows=$(translation_rows "$1" | LC_ALL=C sort)
[[ -z $rows ]] || printf '## 🌐 Translations\n\n| Language | New | Updated | Translated |\n|---|---:|---:|---:|\n%s\n' "$rows"
