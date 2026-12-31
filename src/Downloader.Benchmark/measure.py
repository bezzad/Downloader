"""Run from the workflow's temporary directory on a disposable Linux runner."""
import csv
import os
import random
import statistics
import subprocess
from collections import defaultdict

sizes = [1, 4, 8, 16, 32, 64, 128, 256, 1024]
metrics = ["MiB/s", "CPU ms", "allocated B", "peak RSS B", "reads", "mean B/read"]
rows = defaultdict(list)
rng = random.Random(263)


def measure(scenarios, blocks=sizes):
    for trial in range(1, 4):
        cases = [(scenario, n, size) for scenario, chunks in scenarios.items()
                 for n in chunks for size in blocks]
        rng.shuffle(cases)
        for case in cases:
            variants = ["base", "candidate"]
            rng.shuffle(variants)
            for version in variants:
                scenario, chunks, block = case
                if scenario == "tiny":
                    block = 1 if version == "base" else 32
                command = ["dotnet", f"{version}/Downloader.Benchmark.dll", scenario, str(chunks), str(block)]
                values = subprocess.check_output(command, text=True, timeout=120).strip().split(",")
                assert len(values) == len(metrics), values
                key = (scenario, chunks, block, version)
                raw.writerow([*key, trial, *values])
                output.flush()
                rows[key].append(list(map(float, values)))


with open("runs.csv", "w", newline="") as output:
    raw = csv.writer(output)
    columns = ["link", "chunks", "KiB", "code"]
    raw.writerow([*columns, "trial", *metrics])
    measure({"tiny": [1]}, [32])
    measure({"http": [1, 8], "https": [1, 8], "h2": [1, 8], "limited": [1], "small": [1]})
    tc = ["sudo", "tc", "qdisc"]
    subprocess.run(tc + ["add", "dev", "lo", "root", "netem", "delay", "20ms", "rate", "100mbit"], check=True)
    try:
        measure({"wan": [1, 8]})
    finally:
        subprocess.run(tc + ["del", "dev", "lo", "root"], check=True)

with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
    print("### Median [min, max] of three runs", file=summary)
    print("|" + "|".join(columns + metrics) + "|", file=summary)
    print("|" + "---|" * (len(columns) + len(metrics)), file=summary)
    for key, samples in sorted(rows.items()):
        cells = [f"{statistics.median(v):g} [{min(v):g}, {max(v):g}]" for v in zip(*samples)]
        line = "|" + "|".join([*map(str, key), *cells]) + "|"
        print(line)
        print(line, file=summary)
