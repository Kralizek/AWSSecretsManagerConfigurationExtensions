#!/usr/bin/env python3
"""Summarizes results.jsonl from run.sh into Markdown tables (medians across repetitions)."""
import json
import statistics
import sys
from collections import defaultdict

path = sys.argv[1] if len(sys.argv) > 1 else "results.jsonl"
rows = [json.loads(line) for line in open(path) if line.strip()]
timeouts = [r for r in rows if r.get("timeout")]
rows = [r for r in rows if not r.get("timeout")]

groups = defaultdict(list)
for r in rows:
    key = (r["delayMs"], r["strategy"], r["minWorkers"] if r["minWorkers"] > r["processors"] else None, r["prewarm"], r["n"])
    groups[key].append(r)


def med(rs, field):
    values = [r[field] for r in rs if r.get(field) is not None]
    return statistics.median(values) if values else None


def fmt(v):
    if v is None:
        return "–"
    return f"{v:,.0f}" if v >= 100 else f"{v:.1f}"


print(f"Samples: {len(rows)}; timed out: {len(timeouts)}; processors: {rows[0]['processors']}\n")
for delay in sorted({k[0] for k in groups}):
    print(f"### Injected latency per request: {delay:g} ms\n")
    print("| strategy | min threads | prewarm | N | samples | startup fetch (Build) ms | first fetch done ms | max reader ms | p50 reader ms | pool threads after |")
    print("|---|---|---|---:|---:|---:|---:|---:|---:|---:|")
    order = {"eager": 0, "lock": 1, "locktaskrun": 2, "sharedtask": 3}
    for key in sorted((k for k in groups if k[0] == delay), key=lambda k: (k[3], k[2] or 0, order[k[1]], k[4])):
        rs = groups[key]
        _, strategy, min_threads, prewarm, n = key
        build = med(rs, "buildMs") if strategy == "eager" else None
        print(
            f"| {strategy} | {min_threads or 'default'} | {'yes' if prewarm else 'no'} | {n} | {len(rs)} | {fmt(build)} | "
            f"{fmt(med(rs, 'fetchEndMs'))} | {fmt(med(rs, 'maxMs'))} | {fmt(med(rs, 'p50Ms'))} | {fmt(med(rs, 'threadsAfter'))} |"
        )
    print()

if timeouts:
    print("Timed out:")
    for t in timeouts:
        print(f"- {t['args']}")
