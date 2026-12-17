#!/usr/bin/env bash
# Prints the text the app shows as "What's new": for the version being built, at HEAD, and the releases before it, a
# "# <version>" heading and the plain changelog, newest first. A release with nothing to report is left out.
# Each release is compared as in its release notes: a pre-release with the release before it, a stable release with the
# stable one before it, so that stable users are not shown pre-releases.
# Usage: whatsnew.sh <version>
set -euo pipefail

directory=$(cd "$(dirname "$0")" && pwd)
version=$1
ref=HEAD
count=0
while ((count < 15)); do
  exclude='*-*'
  [[ $version != *-* ]] || exclude=''
  # A tag of this version behind HEAD (a manual build after the release) is part of it, not a release before it.
  # Nothing before the first release: describe fails then.
  previous=$(git describe --tags --abbrev=0 --match 'v*' --exclude "v$version" ${exclude:+--exclude "$exclude"} \
    "$ref^" 2> /dev/null || true)
  notes=$(bash "$directory/changelog.sh" --plain "${previous:+$previous..}$ref")
  if [[ -n $notes ]]; then
    printf '# %s\n\n%s\n\n' "$version" "$notes"
    count=$((count + 1))
  fi
  [[ -n $previous ]] || break
  ref=$previous version=${previous#v}
done
