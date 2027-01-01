"""Paired, interleaved runs of two builds. Usage: paired.py pacing LOAD | download LINK CHUNKS MIB"""
import csv
import os
import random
import statistics as st
import subprocess
import sys

kind, *rest = sys.argv[1:]
rng = random.Random(263)
if kind == "pacing":
    trials, metrics = 15, ["fraction of limit", "peak 500 ms", "longest step ms", "lost ms"]
    cases = [("pacing", rest[0], size) for size in (1, 32)]
else:
    trials, metrics = 30, ["MiB/s", "CPU ms", "allocated B", "peak RSS B", "reads", "mean B/read"]
    os.environ["FAST_MIB"] = rest[2]
    cases = [(rest[0], int(rest[1]), size) for size in (16, 32, 64)]

rows = {}
with open("paired.csv", "w", newline="") as output:
    raw = csv.writer(output)
    raw.writerow(["case", "load/chunks", "KiB", "code", "trial", *metrics])
    for trial in range(trials):
        rng.shuffle(cases)
        for case in cases:
            for code in rng.sample(["base", "candidate"], 2):
                command = ["dotnet", f"{code}/Downloader.Benchmark.dll", *map(str, case)]
                values = subprocess.check_output(command, text=True, timeout=120).strip().split(",")
                assert len(values) == len(metrics), values
                raw.writerow([*case, code, trial, *values])
                rows.setdefault((*case, code), []).append([float(v) for v in values])


def spread(values):
    low, middle, high = st.quantiles(values, n=4)
    return f"{middle:.4g} [{low:.4g}, {high:.4g}]"


lines = [f"### {' '.join(sys.argv[1:])}: median [quartiles] of {trials} pairs",
         "|case|load/chunks|KiB|code|" + "|".join(metrics) + "|", "|" + "---|" * (4 + len(metrics))]
for key, samples in sorted(rows.items(), key=str):
    lines.append("|" + "|".join([*map(str, key), *map(spread, zip(*samples))]) + "|")
lines += [f"### Candidate / base, {metrics[0]}", "|case|load/chunks|KiB|median|95% interval|wins|", "|---|---|---|---|---|---|"]
for case in sorted(cases, key=str):
    ratios = [c[0] / b[0] for b, c in zip(rows[*case, "base"], rows[*case, "candidate"])]
    boot = sorted(st.median(rng.choices(ratios, k=trials)) for _ in range(5000))
    lines.append("|" + "|".join([*map(str, case), f"{st.median(ratios):.3f}", f"{boot[125]:.3f}-{boot[4875]:.3f}",
                                 f"{sum(r > 1 for r in ratios)}/{trials}"]) + "|")
text = "\n".join(lines)
print(text)
with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
    print(text, file=summary)
