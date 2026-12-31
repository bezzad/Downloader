"""One-off comparison of the two debug logging choices on the same runner."""
import csv
import random
import statistics
import subprocess
from collections import defaultdict

rng = random.Random(263)
samples = defaultdict(list)
with open("logging.csv", "w", newline="") as output:
    writer = csv.writer(output)
    writer.writerow(["mode", "KiB", "method", "trial", "MiB/s", "CPU ms", "allocated B", "RSS", "reads", "B/read"])
    for trial in range(1, 8):
        cases = [(mode, block) for mode in ("none", "disabled", "enabled") for block in (1, 32)]
        rng.shuffle(cases)
        for mode, block in cases:
            variants = ["cached", "candidate"]
            rng.shuffle(variants)
            for variant in variants:
                cmd = ["dotnet", f"{variant}/Downloader.Benchmark.dll", "https", "1", str(block), mode]
                values = subprocess.check_output(cmd, text=True, timeout=60).strip().split(",")
                writer.writerow([mode, block, variant, trial, *values])
                samples[mode, block, variant].append(list(map(float, values)))

for key, data in sorted(samples.items()):
    print(*key, *(f"{statistics.median(v):g} [{min(v):g}, {max(v):g}]" for v in zip(*data)))
