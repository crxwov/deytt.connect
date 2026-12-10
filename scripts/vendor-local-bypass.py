"""Import reviewed pinned sources; never execute upstream batch files."""
import hashlib
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PINS = {
    "flowseal": "7ae24b4cb97b25bdeea8ddd20c5abeae1dab0dda",
    "byedpi": "e2684772fbda45f2ff4fc220922a010370534216",
}


def import_sources(flowseal: Path, byedpi: Path):
    for name, source in (("flowseal", flowseal), ("byedpi", byedpi)):
        revision = subprocess.check_output(["git", "-C", str(source), "rev-parse", "HEAD"], text=True).strip()
        if revision != PINS[name]:
            raise ValueError(f"Unexpected {name} revision: {revision}")
        target = ROOT / "third_party" / name
        target.mkdir(parents=True, exist_ok=True)
        if name == "flowseal":
            for directory in ("bin", "lists", "lua"):
                shutil.copytree(source / directory, target / directory, dirs_exist_ok=True)
            shutil.copy2(source / "LICENSE.txt", target / "LICENSE.txt")
            strategies = []
            for batch in sorted(source.glob("general*.bat")):
                raw = batch.read_text(encoding="utf-8-sig")
                command = " ".join(raw.split('"%BIN%winws2.exe"', 1)[1].replace("^\n", " ").replace("^\r\n", " ").splitlines()).strip()
                for key, value in (("BIN", "bin/"), ("LISTS", "lists/"), ("LUA", "lua/"),
                                   ("GameFilterTCP", "12"), ("GameFilterUDP", "12")):
                    command = command.replace(f"%{key}%", value)
                if "%" in command or any(c in command for c in "&|<>\r\n"):
                    raise ValueError(f"Unsupported command syntax: {batch.name}")
                # Windows arguments use quotes for paths and names; no shell is invoked.
                args = [token.replace('"', '') for token in re.findall(r'(?:[^\s"]|"[^"]*")+', command)]
                identifier = re.search(r"\((.+)\)", batch.stem)
                strategies.append({"Id": identifier[1] if identifier else "general", "Arguments": args})
                (target / "strategies").mkdir(exist_ok=True)
                shutil.copy2(batch, target / "strategies" / batch.name)
            assert any(s["Id"] == "ALT11" for s in strategies)
            (target / "strategies.json").write_text(json.dumps(strategies, indent=2), encoding="utf-8")
            # service.bat normally creates these optional empty user lists.
            for filename in ("ipset-exclude-user.txt", "list-exclude-user.txt", "list-general-user.txt"):
                path = target / "lists" / filename
                if not path.exists():
                    path.write_text("", encoding="utf-8")
        else:
            for path in source.iterdir():
                if path.suffix in (".c", ".h") or path.name in ("LICENSE", "README.md", "Makefile"):
                    shutil.copy2(path, target / path.name)
        (target / "REVISION").write_text(revision + "\n", encoding="utf-8")
        hashes = {str(p.relative_to(target)).replace("\\", "/"): hashlib.sha256(p.read_bytes()).hexdigest()
                  for p in sorted(target.rglob("*")) if p.is_file() and p.name != "SHA256SUMS.json"}
        (target / "SHA256SUMS.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")


if __name__ == "__main__":
    import_sources(Path(sys.argv[1]), Path(sys.argv[2]))
