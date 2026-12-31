"""One process per reader and launch. Linux, Python 3 and GNU time. Run after a Release build."""
import argparse
import csv
import io
import os
from pathlib import Path
from statistics import median
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("out", type=Path, help="a new output directory")
parser.add_argument("--entries", type=int, default=10_000)
parser.add_argument("--launches", type=int, default=3)
parser.add_argument("--repeats", type=int, default=9)
parser.add_argument("--framework", choices=["net10.0", "net11.0"], default="net11.0")
parser.add_argument("--single", action="store_true", help="one visible processor and tiered compilation disabled")
args = parser.parse_args()
if not (1 <= args.entries <= 40_000 and 1 <= args.launches <= 21 and 1 <= args.repeats <= 101):
    parser.error("Use 1..40000 entries, 1..21 launches and 1..101 measured repetitions.")

root = Path(__file__).resolve().parents[1]
app = root / "bench" / "Wyciag.Bench" / "bin" / "Release" / args.framework / "Wyciag.Bench.dll"
if not app.is_file():
    parser.error(f"Build {app} first.")
args.out.mkdir(parents=True, exist_ok=False)
env = dict(os.environ)
for flag in ("DOTNET_PROCESSOR_COUNT", "DOTNET_TieredCompilation", "DOTNET_TieredPGO"):
    env.pop(flag, None)
if args.single:
    env.update(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")
readers = ["mt", "mt-ref", "xml", "xml-ref", "csv", "csv-ref", "ai"]
runs = {name: [] for name in readers}
with (args.out / "processes.csv").open("x", newline="", encoding="utf-8") as file:
    writer = None
    for run in range(args.launches):
        for name in (reversed(readers) if run % 2 else readers):
            command = ["/usr/bin/time", "-f", "peak_KiB=%M", "dotnet", str(app),
                       str(args.entries), str(args.repeats), name]
            done = subprocess.run(command, env=env, text=True, capture_output=True, timeout=600)
            if done.returncode:
                raise RuntimeError(f"{name} exited with {done.returncode}. {done.stderr}")
            row, = csv.DictReader(io.StringIO(done.stdout))
            if row["reader"] != name or int(row["entries"]) != args.entries or int(row["repeats"]) != args.repeats:
                raise RuntimeError(f"Unexpected result from {name}.")
            peak, = [int(x[9:]) for x in done.stderr.splitlines() if x.startswith("peak_KiB=")]
            row.update(launch=run + 1, framework=args.framework,
                       runtime="single" if args.single else "default", peak_KiB=peak)
            runs[name].append(row)
            if writer is None:
                writer = csv.DictWriter(file, fieldnames=row.keys(), lineterminator="\n")
                writer.writeheader()
            writer.writerow(row)
            file.flush()
            print(run + 1, name, row["median_ms"], row["median_allocated_B"], flush=True)

with (args.out / "summary.csv").open("x", newline="", encoding="utf-8") as file:
    writer = csv.writer(file, lineterminator="\n")
    writer.writerow(["reader", "entries", "input_bytes", "launches", "repeats", "first_ms", "median_ms",
                     "median_cpu_ms", "median_allocated_B", "max_peak_MiB", "fastest_process_ms", "slowest_process_ms"])
    for name in readers:
        rows = runs[name]
        times = [float(row["median_ms"]) for row in rows]
        metrics = [round(median(float(row[k]) for row in rows), 3)
                   for k in ("first_ms", "median_ms", "median_cpu_ms", "median_allocated_B")]
        writer.writerow([name, args.entries, rows[0]["input_bytes"], args.launches, args.repeats, *metrics,
                         round(max(int(row["peak_KiB"]) for row in rows) / 1024, 3), min(times), max(times)])
