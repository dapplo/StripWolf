#!/usr/bin/env python3
"""Builds the optional text recognition downloads of the desktop app, one ZIP per system.

What goes in, with sizes and SHA-256 hashes, is listed in src/StripWolf/StripWolf.Core/TextRecognition/download.json, which is also
compiled into the app: the app takes a file only when its hash matches. ONNX Runtime comes from nuget.org, the models from Greenshot's
release. Usage: build.py <output folder>
"""
import hashlib
import io
import json
import sys
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPEC = ROOT / "src/StripWolf/StripWolf.Core/TextRecognition/download.json"
LICENSES = Path(__file__).resolve().parent / "licenses"


def fetch(url: str) -> bytes:
    with urllib.request.urlopen(url, timeout=300) as response:
        return response.read()


def checked(entry: dict, content: bytes) -> bytes:
    digest = hashlib.sha256(content).hexdigest()
    if digest != entry["sha256"] or len(content) != entry["size"]:
        sys.exit(f"{entry['name']}: {len(content)} bytes with SHA-256 {digest}, download.json expects {entry['size']} and {entry['sha256']}")
    return content


def main() -> None:
    output = Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=True)
    spec = json.loads(SPEC.read_text(encoding="utf-8"))
    version = spec["onnxRuntime"]
    name = "microsoft.ml.onnxruntime"
    package = zipfile.ZipFile(io.BytesIO(fetch(f"https://api.nuget.org/v3-flatcontainer/{name}/{version}/{name}.{version}.nupkg")))
    shared = [(entry, checked(entry, fetch(spec["modelSource"] + entry["name"]))) for entry in (spec["detection"], spec["recognition"])]
    for entry in spec["licenses"]:
        local = LICENSES / entry["name"]
        shared.append((entry, checked(entry, local.read_bytes() if local.exists() else package.read("ThirdPartyNotices.txt"))))
    for system, files in spec["systems"].items():
        library = files["library"]
        content = checked(library, package.read(f"runtimes/{system}/native/{library['name']}"))
        target = output / f"StripWolf-TextRecognition-{system}.zip"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            for entry, data in [(library, content), *shared]:
                archive.writestr(entry["name"], data)
        print(f"{target.name}: {target.stat().st_size / 1e6:.1f} MB, {(library['size'] + sum(e['size'] for e, _ in shared)) / 1e6:.1f} MB unpacked")


if __name__ == "__main__":
    main()
