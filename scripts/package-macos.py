"""Package a self-contained PawlyCAT macOS publish as a Finder app ZIP."""

import argparse
import hashlib
from pathlib import Path
import plistlib
import re
import struct
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def add_file(archive, source, target, executable=False):
    entry = ZipInfo.from_file(source, target)
    entry.create_system = 3
    entry.external_attr = (0o100755 if executable else 0o100644) << 16
    entry.compress_type = ZIP_DEFLATED
    with source.open("rb") as contents, archive.open(entry, "w") as output:
        while chunk := contents.read(1024 * 1024):
            output.write(chunk)


def package(source, output, version, rid):
    match = re.fullmatch(r"(\d+\.\d+\.\d+)-preview\.(\d+)", version)
    if not match:
        raise ValueError("Expected a numbered PawlyCAT preview version.")
    if not (source / "PawlyCAT.Desktop").is_file() or not (source / "libhostfxr.dylib").is_file():
        raise ValueError("Expected a self-contained macOS PawlyCAT Desktop publish.")
    info = {
        "CFBundleDevelopmentRegion": "en",
        "CFBundleDisplayName": "PawlyCAT",
        "CFBundleExecutable": "PawlyCAT.Desktop",
        "CFBundleIdentifier": "top.pawlycat.desktop",
        "CFBundleName": "PawlyCAT",
        "CFBundlePackageType": "APPL",
        "CFBundleShortVersionString": match[1],
        "CFBundleVersion": match[2],
        "NSHighResolutionCapable": True,
        "PawlyCATPreviewVersion": version,
    }
    project = Path(__file__).resolve().parent.parent
    png = (project / "src/PawlyCAT.Desktop/Assets/Brand/pawlycat-app-logo.png").read_bytes()
    size = struct.unpack_from(">II", png, 16)
    icon_type = {(128, 128): b"ic07", (256, 256): b"ic08", (512, 512): b"ic09", (1024, 1024): b"ic10"}.get(size)
    if icon_type:
        info["CFBundleIconFile"] = "PawlyCAT.icns"
    output.mkdir(parents=True, exist_ok=True)
    target = output / f"PawlyCAT-{version}-{rid}.zip"
    with ZipFile(target, "x", compression=ZIP_DEFLATED, compresslevel=6) as archive:
        archive.writestr("PawlyCAT.app/Contents/Info.plist", plistlib.dumps(info))
        if icon_type:
            icon = struct.pack(">4sI4sI", b"icns", len(png) + 16, icon_type, len(png) + 8) + png
            archive.writestr("PawlyCAT.app/Contents/Resources/PawlyCAT.icns", icon)
        for item in sorted(source.rglob("*")):
            if item.is_file():
                relative = item.relative_to(source)
                executable = item.name in {"PawlyCAT.Desktop", "pawlycat", "createdump"} or item.suffix == ".dylib"
                add_file(archive, item, f"PawlyCAT.app/Contents/MacOS/{relative.as_posix()}", executable)
    with target.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    target.with_suffix(".zip.sha256").write_text(f"{digest}  {target.name}\n", encoding="ascii")
    print(target)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish_directory", type=Path)
    parser.add_argument("output_directory", type=Path)
    parser.add_argument("version")
    parser.add_argument("rid", choices=["osx-arm64", "osx-x64"])
    args = parser.parse_args()
    package(args.publish_directory, args.output_directory, args.version, args.rid)
