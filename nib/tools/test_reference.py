"""Restore only the C# reference libraries for DiffTest into its ignored build cache."""
import hashlib
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile

REV = "7d9e03a2452c45b7c74a6f2f10fe94603ecbb0ac"
SHA256 = "5e13a2f80ec3c407c301f2e50cdca00871d688d65b05a5629d96b8533ebb7689"
URL = f"https://codeload.github.com/OpenTabletDriver/OpenTabletDriver/zip/{REV}"
CACHE = Path(__file__).resolve().parents[1] / "tests/DiffTest/obj" / f"ref-{REV[:7]}"


def restore():
    if CACHE.is_dir():
        return
    print(f"Restoring DiffTest reference {REV}")
    with urlopen(URL, timeout=60) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != SHA256:
        raise ValueError("Unexpected OpenTabletDriver reference archive digest")
    CACHE.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=CACHE.parent) as tmp, ZipFile(BytesIO(data)) as archive:
        root = Path(tmp) / "reference"
        for name in archive.namelist():
            rel = name.removeprefix(f"OpenTabletDriver-{REV}/")
            if rel in ("Directory.Build.props", "LICENSE") or (
                rel.startswith(("OpenTabletDriver.Configurations/", "OpenTabletDriver.Plugin/"))
                and rel.endswith((".cs", ".csproj"))
            ):
                path = root / rel
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(archive.read(name))
        root.rename(CACHE)


if __name__ == "__main__":
    restore()
