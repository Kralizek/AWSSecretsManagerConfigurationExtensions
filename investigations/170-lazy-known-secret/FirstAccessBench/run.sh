#!/usr/bin/env bash
# Runs the first-access benchmark matrix, one process per sample, and appends JSON lines to $OUT.
# Requires a Secrets Manager emulator at $URL (see ../README.md, "Emulator").
set -euo pipefail
cd "$(dirname "$0")"
URL="${URL:-http://localhost:4566}"
OUT="${OUT:-results.jsonl}"
REPS="${REPS:-3}"
TIMEOUT="${TIMEOUT:-240}"

dotnet build -c Release -nologo -v q >/dev/null
BIN=bin/Release/net11.0/FirstAccessBench
"$BIN" setup --url "$URL" >/dev/null

sample() { timeout "$TIMEOUT" "$BIN" sample --url "$URL" "$@" >>"$OUT" || echo "{\"timeout\":true,\"args\":\"$*\"}" >>"$OUT"; }

for rep in $(seq "$REPS"); do
  for delay in 0 100; do
    for n in 1 4 8 16 32 64; do
      for s in eager lock locktaskrun sharedtask; do
        sample --strategy "$s" --n "$n" --delay-ms "$delay"
      done
    done
    for n in 128 256; do
      sample --strategy eager --n "$n" --delay-ms "$delay"
      sample --strategy sharedtask --n "$n" --delay-ms "$delay"
    done
    # Mitigation: enough minimum worker threads for every blocked reader plus the fetch continuation.
    for n in 16 64 256; do
      sample --strategy lock --n "$n" --delay-ms "$delay" --min-threads $((n + 8))
    done
  done
  # Separates the SDK's own cold-start cost from the burst: one unrelated call before the burst.
  for s in eager lock; do
    sample --strategy "$s" --n 1 --delay-ms 100 --prewarm
  done
done
