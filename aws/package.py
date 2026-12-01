#!/usr/bin/env python3
"""Makes the two Lambda zips (arm64, Python 3.13): package.py OUTDIR. Needs `uv`.

Prints the two file names, which carry a hash of the contents, so that CloudFormation
notices new code. build-*.zip holds numpy and pandas; feed-*.zip only the repository code.
"""
import hashlib
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BUILD_FILES = ("aws/lambda_build.py", "scripts/build_flight_sim.py")
FEED_FILES = ("aws/lambda_feed.py", "scripts/stream_replay.py")


def zip_folder(folder, out, name):
    temp = out / f"{name}.tmp"
    with zipfile.ZipFile(temp, "w", zipfile.ZIP_DEFLATED) as z:
        for path in sorted(p for p in folder.rglob("*") if p.is_file()):
            info = zipfile.ZipInfo(path.relative_to(folder).as_posix(), (2020, 1, 1, 0, 0, 0))
            info.external_attr = 0o644 << 16
            z.writestr(info, path.read_bytes(), zipfile.ZIP_DEFLATED)
    final = out / f"{name}-{hashlib.sha256(temp.read_bytes()).hexdigest()[:16]}.zip"
    temp.rename(final)
    return final


def make(out, files, name, packages=()):
    with tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp)
        if packages:
            subprocess.run(["uv", "pip", "install", "--quiet", "--target", str(folder), "--only-binary", ":all:",
                            "--python-platform", "aarch64-manylinux_2_28", "--python-version", "3.13", *packages],
                           check=True)
            for junk in [p for p in folder.rglob("*") if p.is_dir() and p.name in ("tests", "__pycache__")]:
                shutil.rmtree(junk, ignore_errors=True)
        for file in files:
            shutil.copy(ROOT / file, folder)
        return zip_folder(folder, out, name)


def main(out):
    out = Path(out)
    out.mkdir(parents=True, exist_ok=True)
    print(make(out, BUILD_FILES, "build", ("numpy", "pandas")).name)
    print(make(out, FEED_FILES, "feed").name)


if __name__ == "__main__":
    main(sys.argv[1])
