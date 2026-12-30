"""Check the exact Windows executable with synthetic tablet and score data."""
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory


def require(ok, message):
    if not ok:
        raise ValueError(message)


def smoke(exe, work):
    # Each invocation needs fresh evidence. Never inherit a local score/lab mode.
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("NIB_")}
    env.update(NIB_SNAP_OFFLINE="1", NIB_STATS_DIR=str(work / "stats-store"))
    for mode in ("AREA", "FILTERS", "STATS"):
        out = work / mode.lower()
        out.mkdir()
        subprocess.run([exe], check=True, timeout=90, cwd=exe.parent,
                       env=dict(env, NIB_SNAP=str(out), **{"NIB_SNAP_" + mode: "1"}))
        if mode == "AREA":
            checks = (out / "heat-result.txt").read_text().split()
            require(set(checks) == {key + "=True" for key in
                    ("preview", "applied", "filled", "cleared", "first", "reused")}, checks)
        if mode == "STATS":
            lines = (out / "stats-panes.txt").read_text().splitlines()
            for size in ("820x560", "1120x840", "1920x1080", "2560x1369"):
                require(any(line.startswith(size+" left=True right=True fits=True ") for line in lines), lines)
            require("chart errors 0" in lines and "details True" in lines
                    and any(line.startswith("wheel sections True ") for line in lines), lines)
        print(f"offline {mode.lower()} passed")

    for path in ("area/heat-position.png", "filters/filters-1120.png",
                 "stats/stats-1120x840.png", "stats/progress-1120.png"):
        png = (work / path).read_bytes()
        require(png[:8] == b"\x89PNG\r\n\x1a\n" and struct.unpack(">II", png[16:24]) == (1120, 840),
                f"Unexpected screenshot: {path}")


if __name__ == "__main__":
    exe = Path(sys.argv[1]).resolve(strict=True)
    with TemporaryDirectory() as tmp:
        work = Path(tmp)
        smoke(exe, work)
        if len(sys.argv) == 3:
            for mode in ("area", "filters", "stats"):
                shutil.copytree(work / mode, Path(sys.argv[2]) / mode)
