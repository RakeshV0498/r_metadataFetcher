#!/usr/bin/env python3
"""Builds the plugin zips and updates manifest.json, the Jellyfin plugin repository index.

Run from anywhere: python3 scripts/package.py
To release a plugin, raise <Version> in its .csproj, change its changelog below, run this,
and commit the result. A version that is already in the manifest is left untouched.
"""
import datetime
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
BASE_URL = "https://raw.githubusercontent.com/RakeshV0498/r_metadataFetcher/main"
TARGET_ABI = "10.11.0.0"

PLUGINS = [
    {
        "project": "Jellyfin.Plugin.MetadataFetcher",
        "slug": "metadata-fetcher",
        "guid": "7c1f4d2a-93be-4a58-b0c6-2f8d5e417a9b",
        "name": "Metadata Fetcher",
        "description": "Fallback movie metadata for films other providers cannot identify.",
        "overview": "Fallback movie metadata",
        "changelog": "Match more sequels, subtitles, wrong years and upload names; log each lookup.",
    },
    {
        "project": "Jellyfin.Plugin.AnimeFetcher",
        "slug": "anime-fetcher",
        "guid": "3b9a7e15-6c2d-4f81-a94e-d07b25c6f143",
        "name": "Anime Fetcher",
        "description": "Anime metadata from AniList, for messy file names and odd numbering.",
        "overview": "Anime metadata from AniList",
        "changelog": "Episode titles, plots, thumbnails and air dates.",
    },
]


def build(plugin, version, archive):
    project = plugin["project"]
    with tempfile.TemporaryDirectory() as out:
        subprocess.run(["dotnet", "publish", str(ROOT / project), "-c", "Release", "-o", out], check=True)
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
            bundle.write(pathlib.Path(out) / f"{project}.dll", f"{project}.dll")
    return {
        "version": version,
        "changelog": plugin["changelog"],
        "targetAbi": TARGET_ABI,
        "sourceUrl": f"{BASE_URL}/releases/{archive.name}",
        # Jellyfin verifies downloads against an MD5 checksum.
        "checksum": hashlib.md5(archive.read_bytes()).hexdigest(),
        "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }


def main():
    manifest_path = ROOT / "manifest.json"
    old = json.loads(manifest_path.read_text()) if manifest_path.exists() else []
    released = {entry["guid"]: entry["versions"] for entry in old}
    (ROOT / "releases").mkdir(exist_ok=True)
    manifest = []
    for plugin in PLUGINS:
        csproj = ROOT / plugin["project"] / f"{plugin['project']}.csproj"
        version = re.search(r"<Version>(.*?)</Version>", csproj.read_text())[1]
        versions = released.get(plugin["guid"], [])
        if "--rebuild" in sys.argv or not any(v["version"] == version for v in versions):
            archive = ROOT / "releases" / f"{plugin['slug']}_{version}.zip"
            versions = [build(plugin, version, archive)] + [v for v in versions if v["version"] != version]
            print(f"Built {archive.relative_to(ROOT)}")
        manifest.append({
            "guid": plugin["guid"],
            "name": plugin["name"],
            "description": plugin["description"],
            "overview": plugin["overview"],
            "owner": "RakeshV0498",
            "category": "Metadata",
            "versions": versions,
        })
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    print("Wrote manifest.json")


if __name__ == "__main__":
    main()
