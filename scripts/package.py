#!/usr/bin/env python3
"""Builds the plugin zip and updates manifest.json, the Jellyfin plugin repository index.

Run from anywhere: python3 scripts/package.py
To release a new version, change <Version> in the .csproj, run this, and commit the result.
"""
import datetime
import hashlib
import json
import pathlib
import re
import subprocess
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
NAME = "Jellyfin.Plugin.MetadataFetcher"
BASE_URL = "https://raw.githubusercontent.com/RakeshV0498/r_metadataFetcher/main"
GUID = "7c1f4d2a-93be-4a58-b0c6-2f8d5e417a9b"
TARGET_ABI = "10.11.0.0"
CHANGELOG = "Ignore download site names, try more spellings, and use the stated language to choose between equal matches."


def main():
    version = re.search(r"<Version>(.*?)</Version>", (ROOT / NAME / f"{NAME}.csproj").read_text())[1]
    archive = ROOT / "releases" / f"metadata-fetcher_{version}.zip"
    archive.parent.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory() as out:
        subprocess.run(["dotnet", "publish", str(ROOT / NAME), "-c", "Release", "-o", out], check=True)
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
            bundle.write(pathlib.Path(out) / f"{NAME}.dll", f"{NAME}.dll")

    manifest_path = ROOT / "manifest.json"
    old = json.loads(manifest_path.read_text())[0]["versions"] if manifest_path.exists() else []
    release = {
        "version": version,
        "changelog": CHANGELOG,
        "targetAbi": TARGET_ABI,
        "sourceUrl": f"{BASE_URL}/releases/{archive.name}",
        # Jellyfin verifies downloads against an MD5 checksum.
        "checksum": hashlib.md5(archive.read_bytes()).hexdigest(),
        "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }
    manifest = [{
        "guid": GUID,
        "name": "Metadata Fetcher",
        "description": "Fallback movie metadata for films other providers cannot identify.",
        "overview": "Fallback movie metadata",
        "owner": "RakeshV0498",
        "category": "Metadata",
        "versions": [release] + [v for v in old if v["version"] != version],
    }]
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    print(f"Wrote {archive.relative_to(ROOT)} and manifest.json")


if __name__ == "__main__":
    main()
