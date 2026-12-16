"""Compare saved Vulkan stats.gpu intervals (files or run directories).

Use matched scenes, eye sizes and settings without readbacks. Default window:
[-55:-5]. Values are medians and nearest-rank p95 of interval averages, not
frame percentiles or headset cadence. Scopes can overlap and include transitions.
Missing scopes are not zero; counts show how many intervals reported each one.
"""
import argparse
import math
from pathlib import Path
from statistics import median


def window(path, count, skip):
    if path.is_dir():
        path /= "stats.txt"
    with path.open(encoding="utf-8-sig") as stream:
        lines = [line for line in stream if line.startswith("stats.gpu ")]
    end = len(lines) - skip
    if end < count:
        raise ValueError(f"{path}: need {count + skip} GPU intervals, found {len(lines)}")
    rows = []
    frames = 0
    for index in range(end - count, end):
        try:
            fields = dict(token.split("=", 1) for token in lines[index].split()[1:])
            row = {k: float(v) for k, v in fields.items() if k.endswith("_ms")}
            size = int(fields["frames"])
            if size <= 0 or row["span_ms"] <= 0 or not all(math.isfinite(v) and v >= 0 for v in row.values()):
                raise ValueError("invalid frame count or timing")
        except (KeyError, ValueError) as exc:
            raise ValueError(f"{path}: invalid GPU interval {index}: {exc}") from exc
        frames += size
        rows.append(row)
    print(f"{path}: GPU intervals [{end - count}:{end}] of {len(lines)}, {frames} frames")
    return rows


def summarize(rows, key):
    values = sorted(row[key] for row in rows if key in row)
    if not values:
        return None, "missing"
    mid = median(values)
    high = values[math.ceil(.95 * len(values)) - 1]
    return mid, f"{mid:8.3f} {high:8.3f} {len(values):4}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--count", type=int, default=50, help="number of intervals per run")
    parser.add_argument("--skip-tail", type=int, default=5, help="ignore final intervals")
    args = parser.parse_args()
    if args.count < 1 or args.skip_tail < 0:
        parser.error("count must be positive and skip-tail nonnegative")
    try:
        before = window(args.baseline, args.count, args.skip_tail)
        after = window(args.candidate, args.count, args.skip_tail)
    except (OSError, ValueError) as exc:
        parser.error(str(exc))
    keys = set().union(*before, *after)
    print(f"{'GPU scope':32} {'base p50      p95    n':>23} {'trial p50      p95    n':>23}  delta p50 ms")
    for key in sorted(keys, key=lambda k: (k != "span_ms", k)):
        a, left = summarize(before, key)
        b, right = summarize(after, key)
        delta = "n/a" if a is None or b is None else f"{b - a:+.3f}"
        print(f"{key:32} {left:>23} {right:>23} {delta:>13}")


if __name__ == "__main__":
    main()
