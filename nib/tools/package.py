"""Portable package, corresponding source and third-party notices for the Windows build."""
import hashlib
import json
from pathlib import Path
import posixpath
import re
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
NIB = ROOT / "nib"
DIST = ROOT / "dist"


def sources(path):
    patterns = [
        ".github/workflows/windows.yml", "README.md", "nib/LICENSE", "nib/README*", "nib/build.ps1", "nib/assets/nib.ico", "nib/assets/logo*",
        "nib/docs/*.md", "nib/docs/screenshots/*.png",
        "nib/core/Cargo.toml", "nib/core/Cargo.lock", "nib/core/build.rs", "nib/core/build.ps1",
        "nib/core/nib-core.rc", "nib/core/rust/*.rs", "nib/core/rust/catalog.in",
        "nib/tools/*.py", "nib/ui/**/*.cs", "nib/ui/*.axaml", "nib/ui/*.csproj",
        "nib/ui/Assets/*.ttf", "nib/ui/Assets/DejaVu-LICENSE", "nib/tests/DiffTest/*.cs",
        "nib/tests/DiffTest/*.csproj", "nib/tests/DiffTest/upstream/*", "nib/tests/DiffTest/data/*.bin",
        "nib/tests/DiffTest/data/*.lzma", "otd/Directory.Build.props", "otd/README.md", "otd/LICENSE",
        "otd/global.json", "otd/nuget.config", "otd/OpenTabletDriver.Configurations/Configurations/**/*.json"
    ]
    for project in ("OpenTabletDriver.Plugin", "OpenTabletDriver.Configurations"):
        patterns.extend([f"otd/{project}/**/*.cs", f"otd/{project}/*.csproj"])
    with ZipFile(path, "w", ZIP_DEFLATED, compresslevel=9) as z:
        for p in sorted({file for pattern in patterns for file in ROOT.glob(pattern)}):
            rel = p.relative_to(ROOT)
            if p.is_file() and not p.is_symlink() and not {"bin", "obj", "build", "__pycache__"}.intersection(rel.parts):
                z.write(p, rel.as_posix())
    check_sources(path)


def check_sources(path):
    """Verify links inside the ZIP, including case on Windows."""
    with ZipFile(path) as z:
        files = set(z.namelist())
        required = {"README.md", "nib/README.md", "nib/README.txt", "nib/core/Cargo.lock",
                    "nib/ui/Nib.csproj", "nib/tools/smoke.py", "nib/tests/DiffTest/ReviewTests.cs",
                    "nib/core/rust/catalog.in", "nib/docs/benchmarks.md", ".github/workflows/windows.yml"}
        if missing := required - files:
            raise ValueError(f"Missing source files: {sorted(missing)}")
        version = ET.fromstring(z.read("nib/ui/Nib.csproj")).findtext(".//Version")
        if not version or not z.read("nib/README.txt").decode("utf-8-sig").startswith(f"nib {version} "):
            raise ValueError("Guide version differs from the application")
        for name in ("README.md", "nib/README.md", "nib/docs/release.md", "nib/docs/benchmarks.md"):
            body = z.read(name).decode("utf-8-sig")
            if name.endswith("README.md") and f"Changes in {version}<" not in body:
                raise ValueError(f"Wrong version in {name}")
            for link in re.findall(r'(?:\]\(|(?:src|href)=")([^)"#]+)', body):
                if link.startswith(("https://", "http://")):
                    continue
                target = posixpath.normpath(posixpath.join(posixpath.dirname(name), link))
                if target not in files:
                    raise ValueError(f"{name} refers to missing file {link}")


def notices():
    obj = NIB / "ui/obj"
    roots = json.loads((obj / "project.assets.json").read_text("utf-8-sig"))["packageFolders"]
    libs = json.loads((obj / "Release/net10.0/win-x64/nib.deps.json").read_text("utf-8-sig"))["libraries"]
    chunks = ["nib  |  GPL-3.0-only  |  see LICENSE and nib-source.zip",
              "OpenTabletDriver (LGPL-3.0-or-later)  https://github.com/OpenTabletDriver/OpenTabletDriver",
              "Devocub (GPL-3.0-only)  https://github.com/OpenTabletDriver/TabletDriverFilters",
              "RadialFollowCore by AbstractQbit (MPL-2.0)  https://mozilla.org/MPL/2.0/\n"
              "Source and changes in nib/core/rust/radial_follow.rs, reference in nib/tests/DiffTest/upstream.",
              (ROOT / "otd/LICENSE").read_text("utf-8-sig"),
              (NIB / "ui/Assets/DejaVu-LICENSE").read_text("utf-8-sig")]
    import subprocess
    metadata = json.loads(subprocess.check_output(
        ["cargo", "metadata", "--manifest-path", str(NIB / "core/Cargo.toml"),
         "--offline", "--locked", "--format-version", "1"]))
    for crate in metadata["packages"]:
        if crate["name"] == "nib-core":
            continue
        root = Path(crate["manifest_path"]).parent
        licenses = [p for p in root.iterdir() if p.is_file() and p.name.lower().startswith(("license", "copying"))]
        if not licenses:
            raise ValueError(f"Missing Rust license for {crate['name']}")
        chunks.append(f"{crate['name']} {crate['version']} {crate['license']}")
        chunks.extend(p.read_text("utf-8-sig") for p in sorted(licenses))
    for lib in libs:
        if lib.startswith("nib/"):
            continue
        package = lib.removeprefix("runtimepack.").lower()
        directory = next(Path(d) / package for d in roots if (Path(d) / package).is_dir())
        chunks.append(lib)
        licenses = [p for p in directory.iterdir() if p.name.lower() in {"license", "license.txt", "license.md", "third-party-notices.txt"}]
        if licenses:
            chunks.extend(p.read_text("utf-8-sig") for p in sorted(licenses))
        else:
            meta = ET.parse(next(directory.glob("*.nuspec")))
            if (meta.findtext(".//{*}license") == "Apache-2.0" or
                    meta.findtext(".//{*}licenseUrl") == "http://opensource.org/licenses/Apache-2.0"):
                chunks.append(meta.findtext(".//{*}copyright") or meta.findtext(".//{*}authors"))
                chunks.append("Apache License 2.0 (full text included with MongoDB.Bson)")
                if not any("TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION" in text for text in chunks):
                    raise ValueError("Apache 2.0 license text missing")
                continue
            if meta.findtext(".//{*}license") != "MIT":
                raise ValueError(f"Missing license for {lib}")
            chunks.append(meta.findtext(".//{*}copyright") or meta.findtext(".//{*}authors"))
            chunks.append("MIT license text below")
    skia = next(s for s in chunks if "Permission is hereby granted, free of charge" in s and "Xamarin, Inc." in s)
    chunks.append("MIT license\n" + skia[skia.index("Permission is hereby granted, free of charge"):])
    return "\n\n".join(chunks) + "\n"


def check_binary(binary):
    for root in (Path.home(), ROOT):
        for prefix in (str(root), root.as_posix()):
            if any(prefix.encode(encoding) in binary for encoding in ("utf-8", "utf-16le")):
                raise ValueError("Local build path embedded in Windows executable")


def package(stage, core):
    binary = (stage / "nib.exe").read_bytes()
    if stage != DIST / "nib.staging" or core.read_bytes() not in binary:
        raise ValueError("Expected the exact uncompressed core in the staged application")
    check_binary(binary)
    del binary
    sources(stage / "nib-source.zip")
    (stage / "THIRD-PARTY.txt").write_text(notices(), encoding="utf-8", newline="\n")
    names = ["nib.exe", "LICENSE", "README.txt", "README-quiet.txt", "THIRD-PARTY.txt", "nib-source.zip"]
    checks = "".join(f"{hashlib.sha256((stage / name).read_bytes()).hexdigest()}  {name}\n" for name in names)
    (stage / "SHA256SUMS.txt").write_text(checks, encoding="ascii", newline="\n")
    with tempfile.TemporaryDirectory(dir=DIST) as tmp:
        archive = Path(tmp) / "nib.zip"
        with ZipFile(archive, "w", ZIP_DEFLATED, compresslevel=6) as z:
            for name in names + ["SHA256SUMS.txt"]:
                z.write(stage / name, "nib/" + name)
        with ZipFile(archive) as z:
            for line in z.read("nib/SHA256SUMS.txt").decode("ascii").splitlines():
                expected, name = line.split("  ", 1)
                if hashlib.sha256(z.read("nib/" + name)).hexdigest() != expected:
                    raise ValueError(f"Checksum mismatch for {name}")
        for path in [archive, stage / "nib-source.zip"]:
            with ZipFile(path) as z:
                if z.testzip() is not None:
                    raise ValueError(f"Corrupt zip {path.name}")
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        archive.replace(DIST / "nib.zip")
        (DIST / "nib.zip.sha256").write_bytes(f"{digest}  nib.zip\n".encode("ascii"))
    print(f"Verified source and release archives in {DIST}")


if __name__ == "__main__":
    package(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
