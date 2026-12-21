"""Recompute the quiet guide with the compiled filter, using the same noise in each run."""
import math
from pathlib import Path
import random
import subprocess

EXE = Path(__file__).resolve().parents[1] / "core/build/nibtest.exe"
HZ, SIGMA = 700, 0.0254
COUNT, WARMUP = 30000, 500
SPEEDS = (0, 5, 20)


def samples():
    rng = random.Random(472)
    for part, speed in enumerate(SPEEDS):
        for i in range(COUNT):
            x = i * speed / HZ + rng.gauss(0, SIGMA)
            y = rng.gauss(0, SIGMA)
            yield f"{x:.9f} {y:.9f} {(part * COUNT + i) * 1000 / HZ:.6f}\n"


def measure(data, k, power, auto):
    cmd = [EXE, "quiet", str(k), str(power), str(SIGMA)]
    if auto:
        cmd.append("auto")
    result = subprocess.run(cmd, input=data, stdout=subprocess.PIPE, check=True)
    lines = result.stdout.splitlines()
    assert len(lines) == COUNT * len(SPEEDS)
    jitter, lag = 0.0, [0.0, 0.0, 0.0]
    for index, line in enumerate(lines):
        part, i = divmod(index, COUNT)
        if i < WARMUP:
            continue
        x, y = map(float, line.split())
        if part == 0:
            jitter += (x*x + y*y) / 2
        else:
            lag[part] += i * SPEEDS[part] / HZ - x
    n = COUNT - WARMUP
    rest = math.sqrt(jitter/n) / SIGMA * 100
    print(f"{k:>2} {power:>3} {'auto' if auto else 'fixed'} {rest:5.1f}% "
          f"{k*SIGMA*1000:5.1f} um {k*SIGMA*HZ:5.1f} mm/s max", end="")
    for part in (1, 2):
        um = lag[part] * 1000 / n
        print(f"   {um:5.1f} um {um/SPEEDS[part]:5.1f} ms", end="")
    print()


if __name__ == "__main__":
    data = "".join(samples()).encode("ascii")
    print(" k pow mode  rest%    radius   threshold          5 mm/s             20 mm/s")
    for strength in (1, 2, 3, 4, 5, 6, 8, 10, 15, 20):
        measure(data, strength, 2, False)
    for curve in (0.5, 1, 2, 3, 4, 6):
        measure(data, 5, curve, False)
    for strength in (3, 5, 8, 10):
        measure(data, strength, 2, True)
