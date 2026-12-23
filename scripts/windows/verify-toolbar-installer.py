"""Read-only verification of the fork's Velopack installer and its embedded app."""
import argparse
import hashlib
import json
import io
import struct
from pathlib import Path
import xml.etree.ElementTree as ET
import zipfile
import zlib


def assembly_from_bundle(app):
    # .NET HostModel Bundle/Manifest.cs and FileEntry.cs (bundle format v6).
    signature = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
    position = app.index(signature)
    header = struct.unpack_from("<Q", app, position - 8)[0]
    stream = io.BytesIO(app)
    stream.seek(header)

    def string():
        length = shift = 0
        while True:
            byte = stream.read(1)[0]
            length |= (byte & 127) << shift
            if byte < 128:
                return stream.read(length).decode("utf-8")
            shift += 7

    major, minor, count = struct.unpack("<III", stream.read(12))
    assert major == 6 and minor == 0, (major, minor)
    string()  # Bundle ID.
    stream.read(40)  # deps/runtimeconfig locations and flags.
    for _ in range(count):
        offset, size, compressed = struct.unpack("<QQQ", stream.read(24))
        stream.read(1)  # File type.
        name = string()
        if name == "OddSnap.dll":
            payload = app[offset:offset + (compressed or size)]
            result = zlib.decompress(payload, -15) if compressed else payload
            assert len(result) == size
            return result
    raise AssertionError("OddSnap.dll not found in bundle")

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("installer", type=Path)
parser.add_argument("--version", default="0.9.2-toolbar.4")
args = parser.parse_args()
data = args.installer.read_bytes()
with zipfile.ZipFile(args.installer) as archive:
    spec = ET.fromstring(archive.read("AnthonyOnAzure.OddSnap.nuspec"))
    metadata = next(child for child in spec if child.tag.split("}")[-1] == "metadata")
    fields = {child.tag.split("}")[-1]: child.text for child in metadata}
    assert fields["id"] == "AnthonyOnAzure.OddSnap", fields
    assert fields["version"] == args.version, fields
    installed_spec = ET.fromstring(archive.read("lib/app/sq.version"))
    assert ET.tostring(installed_spec) == ET.tostring(spec)
    app = archive.read("lib/app/OddSnap.exe")

# Exact ECMA-335 custom-attribute blob: prolog, two serialized strings, zero named args.
# This checks the embedded AssemblyMetadata value, not a coincidental URL in app text.
key = b"ODDSNAP_UPDATE_REPOSITORY"
value = b"anthonyonazure/odd-snap"
blob = b"\x01\x00" + bytes([len(key)]) + key + bytes([len(value)]) + value + b"\x00\x00"
assembly = assembly_from_bundle(app)
assert blob in assembly, "Fork update-feed assembly metadata missing"
assert args.version.encode() in assembly, "Expected product version missing from app"
print(json.dumps({
    "installer": args.installer.name,
    "size": len(data),
    "sha256": hashlib.sha256(data).hexdigest(),
    "app_sha256": hashlib.sha256(app).hexdigest(),
    "identity": fields["id"],
    "version": fields["version"],
    "update_feed": value.decode(),
    "runtime": fields.get("rid"),
}, indent=2))
