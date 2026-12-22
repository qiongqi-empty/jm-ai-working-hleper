"""Build the per-user Windows installer from a clean publish directory."""
from pathlib import Path
import os
import subprocess
import tempfile
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parent.parent
version = ET.parse(root / "Directory.Build.props").findtext(".//Version")
dist = root / "dist"
dist.mkdir(exist_ok=True)
with tempfile.TemporaryDirectory(dir=dist) as temp:
    app = Path(temp) / "app"
    subprocess.run(["dotnet", "publish", "src/Desktop", "-c", "Release", "-r",
                    "win-x64", "--self-contained", "true", "-p:DebugType=None",
                    "-o", str(app)], cwd=root, check=True)
    with (Path(temp) / "files.nsh").open("w", encoding="utf-8-sig") as manifest:
        for path in sorted(app.rglob("*"), reverse=True):
            relative = path.relative_to(app).as_posix().replace("/", "\\")
            command = "RMDir" if path.is_dir() else "Delete"
            print(f'{command} "$INSTDIR\\{relative}"', file=manifest)
    flag = "/" if os.name == "nt" else "-"
    subprocess.run(["makensis", flag+"V2", flag+"DStage=" + Path(temp).name,
                    flag+"DAppVersion=" + version,
                    "installer/setup.nsi"], cwd=root, check=True)
