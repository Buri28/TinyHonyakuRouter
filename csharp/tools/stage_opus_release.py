"""Copy the OPUS-MT distribution source into the flat file names of the GitHub release (tag opus-mt-v1).

    python csharp/tools/stage_opus_release.py <dist/opus-mt> <output>

A release asset cannot be in a folder, so <model>/<file> becomes <model>.<file> (the C# app asks a URL
source for these names, ModelDownload.OpusAssetName). The add-on zip and MODEL-NOTICES.md keep their
names. Every model file is checked against csharp/TinyHonyakuRouter/Resources/tables.json, and the add-on
zip against csharp/TinyHonyakuRouter/Translation/OpusRelease.cs, before it is copied.
"""

import argparse
import hashlib
import json
import re
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TABLES = ROOT / "csharp" / "TinyHonyakuRouter" / "Resources" / "tables.json"
RELEASE = ROOT / "csharp" / "TinyHonyakuRouter" / "Translation" / "OpusRelease.cs"
ARCHIVE = "TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip"


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def check(path, size, digest):
    if not path.is_file():
        sys.exit(f"missing: {path}")
    if path.stat().st_size != size or sha256(path) != digest:
        sys.exit(f"size or sha256 differs: {path}")


def model_files():
    tables = json.loads(TABLES.read_text(encoding="utf-8"))
    return {model["model"]: [(name, size, digest) for name, (size, digest) in model["files"].items()]
            for model in tables["opus_models"]}


def archive_record():
    text = RELEASE.read_text(encoding="utf-8")
    size = re.search(r"ArchiveSize\s*=\s*(\d+)", text)
    digest = re.search(r'ArchiveHash\s*=\s*"([0-9a-f]{64})"', text)
    if not size or not digest:
        sys.exit(f"no ArchiveSize / ArchiveHash in {RELEASE}")
    return int(size.group(1)), digest.group(1)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path, help="dist/opus-mt (add-on zip, MODEL-NOTICES.md and one folder per model)")
    parser.add_argument("output", type=Path, help="Empty or missing folder for the release assets")
    args = parser.parse_args()
    if args.output.exists() and any(args.output.iterdir()):
        sys.exit(f"not empty: {args.output}")
    args.output.mkdir(parents=True, exist_ok=True)

    copies = [(args.source / ARCHIVE, ARCHIVE, *archive_record())]
    for model, files in model_files().items():
        for name, size, digest in files:
            copies.append((args.source / model / name, f"{model}.{name}", size, digest))
    for path, _, size, digest in copies:
        check(path, size, digest)
    notices = args.source / "MODEL-NOTICES.md"
    if not notices.is_file():
        sys.exit(f"missing: {notices}")

    for path, name, _, _ in copies:
        shutil.copyfile(path, args.output / name)
    shutil.copyfile(notices, args.output / notices.name)
    for path in sorted(args.output.iterdir()):
        print(f"{path.stat().st_size:>11}  {path.name}")


if __name__ == "__main__":
    main()
