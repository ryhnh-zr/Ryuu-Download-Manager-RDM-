"""Package a self-contained RDM publish directory, preserving Unix executable modes."""
import argparse
import io
import plistlib
import tarfile
from pathlib import Path

def package(source, output, rid, version):
    mac = rid.startswith("osx-")
    root = "RDM.app/Contents/MacOS" if mac else "RDM"
    with tarfile.open(output, "w:gz", compresslevel=6) as archive:
        for path in sorted(source.rglob("*")):
            if not path.is_file():
                continue
            entry = archive.gettarinfo(str(path), root + "/" + path.relative_to(source).as_posix())
            entry.mode = 0o755 if path.name == "RDM" or path.suffix in (".so", ".dylib") else 0o644
            with path.open("rb") as stream:
                archive.addfile(entry, stream)
        if mac:
            data = plistlib.dumps(dict(CFBundleName="Ryuu Download Manager", CFBundleDisplayName="Ryuu Download Manager",
                CFBundleExecutable="RDM", CFBundleIdentifier="io.github.ryhnh-zr.rdm",
                CFBundleVersion=version, CFBundleShortVersionString=version, CFBundlePackageType="APPL",
                NSHighResolutionCapable=True))
            info = tarfile.TarInfo("RDM.app/Contents/Info.plist")
            info.size = len(data)
            archive.addfile(info, io.BytesIO(data))

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("rid", choices=["osx-arm64", "osx-x64", "linux-x64"])
    parser.add_argument("version")
    args = parser.parse_args()
    package(args.source, args.output, args.rid, args.version)
