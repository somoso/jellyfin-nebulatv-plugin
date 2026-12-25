"""Adds a packaged version to a Jellyfin plugin repository manifest.

Usage: update_manifest.py META_JSON ZIP SOURCE_URL CHANGELOG MANIFEST
MANIFEST is updated in place, or created if it doesn't exist.
"""
import hashlib, json, sys
from datetime import datetime, timezone
from pathlib import Path

meta_path, package, source_url, changelog, manifest_path = sys.argv[1:]
manifest_path = Path(manifest_path)
meta = json.loads(Path(meta_path).read_text())
plugins = json.loads(manifest_path.read_text()) if manifest_path.exists() else []

previous = next((p for p in plugins if p["guid"] == meta["guid"]), {"versions": []})
if any(v["version"] == meta["version"] for v in previous["versions"]):
    sys.exit(f"Version {meta['version']} is already in the manifest.")

version = {
    "version": meta["version"],
    "changelog": changelog,
    "targetAbi": meta["targetAbi"],
    "sourceUrl": source_url,
    # Jellyfin only supports MD5 here.
    "checksum": hashlib.md5(Path(package).read_bytes()).hexdigest(),
    "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}
plugin = {key: meta[key] for key in ("guid", "name", "description", "overview", "owner", "category")}
plugin["versions"] = [version, *previous["versions"]]
manifest_path.write_text(json.dumps([plugin, *(p for p in plugins if p is not previous)], indent=2) + "\n")
