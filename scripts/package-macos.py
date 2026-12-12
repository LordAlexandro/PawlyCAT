"""Package a self-contained PawlyCAT macOS publish as a Finder app ZIP or DMG."""

import argparse
import hashlib
import json
from pathlib import Path
import plistlib
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def add_file(archive, source, target, executable=False):
    entry = ZipInfo.from_file(source, target)
    entry.create_system = 3
    entry.external_attr = (0o100755 if executable else 0o100644) << 16
    entry.compress_type = ZIP_DEFLATED
    with source.open("rb") as contents, archive.open(entry, "w") as output:
        while chunk := contents.read(1024 * 1024):
            output.write(chunk)


def bundle_metadata(version, revision=None):
    legacy = re.fullmatch(r"(\d+\.\d+\.\d+)-preview\.(\d+)", version)
    named = re.fullmatch(r"preview\.(\d+\.\d+\.\d+)", version)
    if legacy:
        short_version, preview_number = legacy.groups()
        build_number = preview_number if revision is None else f"{preview_number}.{revision}"
    elif named:
        short_version = named[1]
        build_number = str(revision or 1)
    else:
        raise ValueError("Expected a PawlyCAT preview version.")
    info = {
        "CFBundleDevelopmentRegion": "en",
        "CFBundleDisplayName": "PawlyCAT",
        "CFBundleExecutable": "PawlyCAT.Desktop",
        "CFBundleIdentifier": "top.pawlycat.desktop",
        "CFBundleName": "PawlyCAT",
        "CFBundlePackageType": "APPL",
        "CFBundleShortVersionString": short_version,
        "CFBundleVersion": build_number,
        "NSHighResolutionCapable": True,
        "PawlyCATPreviewVersion": version,
    }
    project = Path(__file__).resolve().parent.parent
    png = (project / "src/PawlyCAT.Desktop/Assets/Brand/pawlycat-app-logo.png").read_bytes()
    size = struct.unpack_from(">II", png, 16)
    icon_type = {(128, 128): b"ic07", (256, 256): b"ic08", (512, 512): b"ic09", (1024, 1024): b"ic10"}.get(size)
    icon = None
    if icon_type:
        info["CFBundleIconFile"] = "PawlyCAT.icns"
        icon = struct.pack(">4sI4sI", b"icns", len(png) + 16, icon_type, len(png) + 8) + png
    return plistlib.dumps(info), icon


def package(source, output, version, rid):
    if not (source / "PawlyCAT.Desktop").is_file() or not (source / "libhostfxr.dylib").is_file():
        raise ValueError("Expected a self-contained macOS PawlyCAT Desktop publish.")
    info, icon = bundle_metadata(version)
    output.mkdir(parents=True, exist_ok=True)
    target = output / f"PawlyCAT-{version}-{rid}.zip"
    with ZipFile(target, "x", compression=ZIP_DEFLATED, compresslevel=6) as archive:
        archive.writestr("PawlyCAT.app/Contents/Info.plist", info)
        if icon is not None:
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


def copy_single_file_publish(source, executable, destination, ignored=()):
    if not (source / executable).is_file():
        raise ValueError(f"Missing macOS executable: {source / executable}")
    for item in sorted(source.iterdir()):
        if item.name in ignored and item.is_file():
            continue
        if not item.is_file() or (item.name != executable and item.suffix != ".dylib"):
            raise ValueError(f"Unexpected single-file publish output: {item}")
        target = destination / item.name
        if target.exists():
            if item.read_bytes() != target.read_bytes():
                raise ValueError(f"Desktop and CLI ship different copies of {item.name}.")
            continue
        shutil.copyfile(item, target)
        target.chmod(0o755)


def package_dmg(source, cli_source, output, version, rid, signer, zapp, updater_source=None,
                revision=None, release_sequence=None):
    info, icon = bundle_metadata(version, revision)
    output.mkdir(parents=True, exist_ok=True)
    suffix = "" if revision is None or (revision == 1 and version.startswith("preview.")) else f"-rev{revision}"
    target = output / f"PawlyCAT-{version}-{rid}{suffix}.dmg"
    if target.exists():
        raise FileExistsError(target)

    # Only native code lives in MacOS. The .NET single-file hosts seal managed dependencies.
    with tempfile.TemporaryDirectory(prefix="pawlycat-dmg-", dir=output) as scratch:
        app = Path(scratch) / "PawlyCAT.app"
        contents = app / "Contents"
        binaries = contents / "MacOS"
        binaries.mkdir(parents=True)
        (contents / "Info.plist").write_bytes(info)
        resources = contents / "Resources"
        resources.mkdir()
        if icon is not None:
            (resources / "PawlyCAT.icns").write_bytes(icon)
        copy_single_file_publish(source, "PawlyCAT.Desktop", binaries, ignored=("pawlycat.runtimeconfig.json",))
        copy_single_file_publish(cli_source, "pawlycat", binaries)
        if updater_source is not None:
            copy_single_file_publish(updater_source, "PawlyCAT.Updater", binaries)
            protocol_version = version.removeprefix("preview.") + "-preview" if version.startswith("preview.") else version
            release = {"version": protocol_version, "runtimeId": rid, "revision": revision, "releaseSequence": release_sequence}
            (resources / "mac-update.json").write_text(json.dumps(release) + "\n", encoding="utf-8")

        subprocess.run([str(signer), "sign", str(app)], check=True)
        if not (contents / "_CodeSignature/CodeResources").is_file():
            raise ValueError("The application bundle is missing its signed resource manifest.")
        if sys.platform == "darwin":
            subprocess.run(["codesign", "--verify", "--deep", "--strict", str(app)], check=True)

        # Keep the signed bytes for future delta generation, outside the mounted image.
        if updater_source is not None:
            shutil.copytree(app, output / "baselines" / rid / app.name)
        image = Path(scratch) / target.name
        subprocess.run([str(zapp), "dmg", "--no-config", "--no-sign", "--no-notarize", "--fs", "hfsplus",
                        "--format", "udzo", "--title", "PawlyCAT", "--app", str(app), "--out", str(image)], check=True)
        image.rename(target)
    print(target)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish_directory", type=Path)
    parser.add_argument("output_directory", type=Path)
    parser.add_argument("version")
    parser.add_argument("rid", choices=["osx-arm64", "osx-x64"])
    parser.add_argument("--cli-directory", type=Path, help="Self-contained single-file CLI publish for DMG packaging")
    parser.add_argument("--rcodesign", type=Path, help="Path to the app bundle signer for DMG packaging")
    parser.add_argument("--zapp", type=Path, help="Path to the DMG packager")
    parser.add_argument("--updater-directory", type=Path, help="Self-contained single-file update helper publish")
    parser.add_argument("--revision", type=int, help="Mac package revision within the displayed version")
    parser.add_argument("--release-sequence", type=int, help="Monotonic sequence within the Mac architecture feed")
    args = parser.parse_args()
    dmg_options = (args.cli_directory, args.rcodesign, args.zapp)
    update_options = (args.updater_directory, args.revision, args.release_sequence)
    if any(option is not None for option in update_options):
        if not all(dmg_options) or not all(update_options) or not 0 < args.revision <= 99 or args.release_sequence < 1:
            parser.error("The updater directory, revision (1–99), and positive sequence require DMG packaging")
    if any(dmg_options):
        if not all(dmg_options):
            parser.error("DMG packaging requires --cli-directory, --rcodesign and --zapp together")
        package_dmg(args.publish_directory, args.cli_directory, args.output_directory.resolve(), args.version,
                    args.rid, args.rcodesign.resolve(), args.zapp.resolve(), *update_options)
    else:
        package(args.publish_directory, args.output_directory, args.version, args.rid)
