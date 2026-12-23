"""Stage the independent workflow distribution and project descriptor after tests."""
from pathlib import Path
import hashlib
import json
import re
import shutil

root = Path(__file__).resolve().parents[1]
source = root / "workflows" / "official.json"
pack = json.loads(source.read_bytes())
version, build = pack["version"], pack["build"]
if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version) or type(build) is not int or build < 1:
    raise ValueError("Invalid workflow version or build")
dist = root / "dist"
dist.mkdir(exist_ok=True)
output = dist / f"AIWorkAssistant-workflows-v{version}-b{build}.json"
shutil.copyfile(root / "hub.json", dist / "hub.json")
shutil.copyfile(source, output)
print(hashlib.sha256(output.read_bytes()).hexdigest(), output.name)
