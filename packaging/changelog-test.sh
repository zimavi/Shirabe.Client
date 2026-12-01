#!/usr/bin/env bash
# Self-check of changelog.sh against a throwaway repository. Run: bash packaging/changelog-test.sh
set -euo pipefail

script=$(cd "$(dirname "$0")" && pwd)/changelog.sh
repo=$(mktemp -d)
trap 'rm -rf "$repo"' EXIT
cd "$repo"
git init -q
git config core.autocrlf false
commit() {
  git add -A
  git -c user.name=test -c user.email=test@example.com -c commit.gpgsign=false commit -q --allow-empty --cleanup=verbatim -m "$1"
}
# strings <file suffix> <key=text>...: writes a resource file laid out like the app's, with CRLF line ends.
strings() {
  local file=Shirabe.Client/Resources/Strings$1.resx pair
  shift
  mkdir -p "${file%/*}"
  {
    printf '<root>\r\n'
    for pair; do
      printf '    <data name="%s" xml:space="preserve"><value>%s</value>\r\n        <comment>c</comment></data>\r\n' \
        "${pair%%=*}" "${pair#*=}"
    done
    printf '</root>\r\n'
  } > "$file"
}

strings "" a=A b=B c=C d=D
strings .uk-UA a=old
strings .de-DE a=same
commit "feat: before the range"
base=$(git rev-parse HEAD)
# Ukrainian: one updated, one new over two lines, one empty and one without an English text (neither counts).
strings .uk-UA a=changed $'b=two\nlines' c= gone=x
strings .ja-JP d=new
commit "New translations"
commit "feat(ui): add \$(a) *page*"
commit "feat: add an unscoped one"
commit "feat(audio): handle List<T> & keep \`Map<K>\` <b>"
commit "feat(ui): add a newer page"
commit "Fix: repair seeking"
commit "perf: scan faster"
commit "chore: left out"
commit "Add something without a type"
commit "refactor!: drop the old format"
commit $'fix: move the data\n\nSome text.\n\nBREAKING CHANGE: the <data> folder\nis new.\n\nSigned-off-by: someone'

output=$(GITHUB_SERVER_URL=https://example.com GITHUB_REPOSITORY=owner/repo bash "$script" "$base..HEAD")
newest=$(git log -1 --format='([`%h`](https://example.com/owner/repo/commit/%H))')
grep -qF -- "- move the data $newest" <<< "$output" || { echo "wrong commit link" >&2; exit 1; }
actual=$(sed -E 's/ \(\[`[0-9a-f]{7,}`\]\([^)]*\)\)$//' <<< "$output")
expected='## 💥 Breaking changes

- move the data
  the &lt;data> folder is new.
- drop the old format

## ✨ Features

- **audio:** handle List&lt;T> & keep `Map<K>` &lt;b>
- **ui:** add a newer page
- **ui:** add $(a) *page*
- add an unscoped one

## 🐛 Bug fixes

- repair seeking

## ⚡ Performance

- scan faster

## 🌐 Translations

| Language | New | Updated | Translated |
|---|---:|---:|---:|
| Japanese | 1 | 0 | 25% |
| Ukrainian | 1 | 1 | 50% |'
diff <(echo "$expected") <(echo "$actual")

# Without an earlier release every translated string is new.
grep -qF '| German | 1 | 0 | 25% |' <<< "$(bash "$script" HEAD)" || { echo "wrong whole-history translations" >&2; exit 1; }
[[ -z $(bash "$script" HEAD..HEAD) ]]
! bash "$script" no-such-tag..HEAD > /dev/null 2>&1 || { echo "a bad range must fail" >&2; exit 1; }
echo "changelog.sh: ok"
