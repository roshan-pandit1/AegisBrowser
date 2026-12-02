"""Read-only integrity check of the previously reviewed V4.4B candidate."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import stat
import zipfile

root = Path(__file__).resolve().parents[2]
archive = root / "artifacts/AegisBrowser-V44B-development-20261201r1.zip"
app = root / "artifacts/webview2-v44b-development-20261201r1/app"
expected_zip = "6E0A074A76AC5456AB8B0D2DC02E8B861269C08DF0268A67A9C3DEE99C63D9E9"
expected_manifest = "0E07236DF8EC336C7E587EBCBC5A6BB43E38456F359FFBA63BE84EA69BDC24AB"

def digest(stream):
    result = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        result.update(block)
    return result.hexdigest().upper()

def is_reparse(path):
    return bool(os.lstat(path).st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)

with archive.open("rb") as stream:
    if digest(stream) != expected_zip: raise SystemExit("Archive hash mismatch")
for path in (root, root / "artifacts", app.parent, app):
    if is_reparse(path): raise SystemExit("Reparse point in candidate path")
with zipfile.ZipFile(archive) as z:
    names = z.namelist()
    if len(names) != len(set(n.casefold() for n in names)): raise SystemExit("Duplicate archive entry")
    raw = z.read("ARTIFACT-MANIFEST.json")
    if hashlib.sha256(raw).hexdigest().upper() != expected_manifest: raise SystemExit("Manifest hash mismatch")
    if (app / "ARTIFACT-MANIFEST.json").read_bytes() != raw: raise SystemExit("Extracted manifest mismatch")
    entries = json.loads(raw)["files"]
    if len(entries) != 317 or set(names) != set(entries) | {"ARTIFACT-MANIFEST.json"}:
        raise SystemExit("Unexpected archive inventory")
    for name, record in entries.items():
        relative = PurePosixPath(name)
        if relative.is_absolute() or ".." in relative.parts or "\\" in name or ":" in name:
            raise SystemExit("Unsafe path")
        target = app.joinpath(*relative.parts)
        for part in (target, *target.parents):
            if part == app.parent: break
            if is_reparse(part): raise SystemExit("Reparse entry")
        if not target.is_file() or target.stat().st_size != record["size"]: raise SystemExit("Extracted size mismatch")
        with target.open("rb") as stream:
            if digest(stream) != record["sha256"]: raise SystemExit("Extracted hash mismatch")
        with z.open(name) as stream:
            if digest(stream) != record["sha256"]: raise SystemExit("Archive payload mismatch")
    local = {p.relative_to(app).as_posix() for p in app.rglob("*") if p.is_file()}
    if local != set(names): raise SystemExit("Unexpected extracted inventory")
print("V44B_CANDIDATE_VERIFIED=317")
