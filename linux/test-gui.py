"""Headless test of the same command protocol used by the Avalonia app."""
from pathlib import Path
from tempfile import TemporaryDirectory
import subprocess
import sys

binary = Path(sys.argv[1]).resolve()
with TemporaryDirectory() as root:
    def run(cmd):
        result = subprocess.run([binary, "--gui-test", root, "1920", "1080"],
                                input=cmd + "\nquit\n", text=True, capture_output=True,
                                timeout=12, check=True)
        assert "err " not in result.stdout, result.stdout[:500]
        return result.stdout
    s = run("""profile-begin
tablet.area 152 95 76 47.5 180
display.area 1920 1080 960 540
filter.resample on 2000 1 immediate
profile-end
save
trace-start
simulate
trace-read
heat 42
preview-begin
tablet.area 152 95 76 47.5 0
profile-end
simulate
preview-end
simulate
heat-reset
heat 43""")
    positions = [int(x.split()[1]) for x in s.splitlines() if x.startswith("sample ")]
    assert len(positions)==3 and positions[0]==positions[2] and positions[0]<32768<positions[1], positions
    assert 'ok save' in s and 'trace-end' in s
    assert len(s.split('trace-begin\n')[1].split('trace-end')[0].splitlines())==1000
    assert ' 1000 42\n' in s and 'heat-begin 96 60 0 0 43' in s
    assert 'active-ms 999\ntrail ' in s and 'active-ms 0\nheat-end' in s
    assert "profile-begin saved" in run("reload\nnoise-reset")
    for mode in ("filter.devocub on 15 1000 3 1 0 1", "filter.resample on 1000 0.5"):
        s = run("profile-begin\n"+mode+"\nprofile-end\nsimulate")
        assert "reports 1000" in s
    print("desktop protocol, filters, live mapping, profile, preview, trace and heatmap passed")
