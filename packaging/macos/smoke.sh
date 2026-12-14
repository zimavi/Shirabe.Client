#!/usr/bin/env bash
# Starts a packaged Shirabe.app and fails unless it is still running a while later and has made its library.
# It uses a scratch library, so it also works by hand: bash packaging/macos/smoke.sh /Applications/Shirabe.app
set -uo pipefail

app=$1
seconds=${2:-20}
data=$(mktemp -d)

SHIRABE_LIBRARY_DB="$data/library.db" "$app/Contents/MacOS/Shirabe" > "$data/output.log" 2>&1 &
pid=$!
trap 'kill -9 "$pid" 2>/dev/null; wait "$pid" 2>/dev/null; rm -rf "$data"' EXIT

fail() {
  echo "::error::$1"
  cat "$data/output.log"
  exit 1
}

sleep "$seconds"
if ! kill -0 "$pid" 2>/dev/null; then
  wait "$pid"
  fail "Shirabe stopped within $seconds s of starting (exit code $?)"
fi
[[ -f "$data/library.db" ]] || fail "Shirabe is running but has made no library, so it did not finish starting"
echo "Shirabe started and was still running after $seconds s"
