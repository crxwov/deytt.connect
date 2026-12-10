"""Package the local working sources and dependency licenses without secrets/builds."""
import hashlib
import json
import shutil
import subprocess
import tarfile
import zipfile
from pathlib import Path

root = Path(__file__).resolve().parents[1]
output = root.parent / "build/connect-local-dpi"
licenses = root / "licenses/local-bypass"
licenses.mkdir(parents=True, exist_ok=True)
shutil.copy2(root / "third_party/flowseal/LICENSE.txt", licenses / "FLOWSEAL-MIT.txt")
shutil.copy2(root / "third_party/byedpi/LICENSE", licenses / "BYEDPI-MIT.txt")
shutil.copy2(Path("E:/projects/_scratch/connect-windivert-source/LICENSE"), licenses / "WINDIVERT-LICENSE.txt")
with tarfile.open(output / "sources/cygwin-3.4.10-source.tar.gz") as archive:
    for member, destination in (("winsup/CYGWIN_LICENSE", "CYGWIN-LICENSE.txt"),
                                ("COPYING3", "GPL-3.txt"), ("COPYING3.LIB", "LGPL-3.txt")):
        (licenses / destination).write_bytes(archive.extractfile("newlib-cygwin-cygwin-3.4.10/" + member).read())
with zipfile.ZipFile(output / "sources/zapret2-038c97e-source.zip") as archive:
    (licenses / "ZAPRET2-LICENSE.txt").write_bytes(archive.read("docs/LICENSE.txt"))
paths = subprocess.check_output(["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], cwd=root).decode().split("\0")
identity = {}
with zipfile.ZipFile(output / "sources/connect-0.11.183-working-source.zip", "w", zipfile.ZIP_DEFLATED) as archive:
    for relative in paths:
        path = root / relative
        if not relative or not path.is_file():
            continue
        if path.suffix.lower() in (".exe", ".dll", ".sys", ".aar", ".apk", ".msi"):
            continue
        if path.name == "AGENTS.md":
            continue
        content = path.read_bytes()
        archive.writestr(relative, content)
        identity[relative] = hashlib.sha256(content).hexdigest()
    archive.writestr("LOCAL-SOURCE-MANIFEST.json", json.dumps(identity, indent=2))
(output / "source-manifest.json").write_text(json.dumps({
    "base_commit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=root, text=True).strip(),
    "dirty": True, "files": identity,
}, indent=2), encoding="utf-8")
