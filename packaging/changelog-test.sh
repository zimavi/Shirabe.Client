#!/usr/bin/env bash
# Self-check of changelog.sh against a throwaway repository. Run: bash packaging/changelog-test.sh
set -euo pipefail

script=$(cd "$(dirname "$0")" && pwd)/changelog.sh
repo=$(mktemp -d)
trap 'rm -rf "$repo"' EXIT
cd "$repo"
git init -q
commit() {
  git -c user.name=test -c user.email=test@example.com -c commit.gpgsign=false commit -q --allow-empty --cleanup=verbatim -m "$1"
}

commit "feat: before the range"
base=$(git rev-parse HEAD)
commit "feat(ui): add \$(a) *page*"
commit "Fix: repair seeking"
commit "perf: scan faster"
commit "chore: left out"
commit "Add something without a type"
commit "refactor!: drop the old format"
commit $'fix: move the data\n\nSome text.\n\nBREAKING CHANGE: the folder\nis new.\n\nSigned-off-by: someone'

actual=$(bash "$script" "$base..HEAD" | sed -E 's/ \([0-9a-f]{7,}\)$//')
expected='## Breaking changes

- move the data
  the folder is new.
- drop the old format

## Features

- **ui:** add $(a) *page*

## Bug fixes

- repair seeking

## Performance

- scan faster'
diff <(echo "$expected") <(echo "$actual")

[[ -z $(bash "$script" HEAD..HEAD) ]]
! bash "$script" no-such-tag..HEAD > /dev/null 2>&1 || { echo "a bad range must fail" >&2; exit 1; }
echo "changelog.sh: ok"
