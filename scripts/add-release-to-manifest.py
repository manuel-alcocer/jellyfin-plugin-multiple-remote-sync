#!/usr/bin/env python3
"""Adds (or replaces) a version entry in manifest.json for a built zip.

Usage:
  scripts/add-release-to-manifest.py VERSION ["changelog text"] [--tag TAG] [--changelog-file FILE]

VERSION is the 4-part plugin version (e.g. 1.1.0.0). The zip must exist at
dist/multiple-remote-sync_VERSION.zip and be uploaded as an asset of the GitHub release TAG
(default: vVERSION).
"""
import argparse
import datetime
import hashlib
import json
import pathlib

REPO = "manuel-alcocer/jellyfin-plugin-multiple-remote-sync"
GUID = "6f1c2a4e-8b7d-4e5f-9a3b-2c1d0e9f8a71"
TARGET_ABI = "12.0.0.0"

parser = argparse.ArgumentParser()
parser.add_argument("version")
parser.add_argument("changelog", nargs="?", default="")
parser.add_argument("--tag")
parser.add_argument("--changelog-file")
args = parser.parse_args()
version = args.version
tag = args.tag or f"v{version}"
changelog = args.changelog
if args.changelog_file:
    changelog = pathlib.Path(args.changelog_file).read_text().strip()
if not changelog:
    changelog = f"https://github.com/{REPO}/releases/tag/{tag}"
root = pathlib.Path(__file__).resolve().parent.parent
zip_path = root / "dist" / f"multiple-remote-sync_{version}.zip"
manifest_path = root / "manifest.json"

checksum = hashlib.md5(zip_path.read_bytes()).hexdigest()
manifest = json.loads(manifest_path.read_text()) if manifest_path.exists() else [{
    "guid": GUID,
    "name": "Multiple Remote Sync",
    "description": "Compare libraries with other Jellyfin servers and download or replace media from them.",
    "overview": "Compare and sync movies and music libraries with remote Jellyfin servers",
    "owner": "manuel-alcocer",
    "category": "General",
    "versions": [],
}]

plugin = manifest[0]
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, {
    "version": version,
    "changelog": changelog,
    "targetAbi": TARGET_ABI,
    "sourceUrl": f"https://github.com/{REPO}/releases/download/{tag}/multiple-remote-sync_{version}.zip",
    "checksum": checksum,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
manifest_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
print(f"manifest.json updated: {version} md5={checksum}")
