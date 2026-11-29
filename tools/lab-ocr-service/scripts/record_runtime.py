"""Setup only: --local pins a rebuild only if its locked native inventory matches."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--local", action="store_true")
    options = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    target = root / "runtime.lock.json"
    if target.exists() and not options.local:
        raise SystemExit("runtime_lock_already_exists")
    image = json.loads(subprocess.check_output(["docker", "image", "inspect", "smart-nutrition-lab-ocr:u10"]))[0]
    script = '''import hashlib,json,pathlib,subprocess,sys
packages=[]
for line in subprocess.check_output(["dpkg-query","-W","-f=${Package}\\t${Version}\\n"],text=True).splitlines():
 name,version=line.split("\\t")
 p=pathlib.Path("/usr/share/doc")/name/"copyright"
 raw=p.read_bytes() if p.is_file() else b""
 packages.append({"name":name,"version":version,"licenseText":raw.decode("utf-8",errors="replace"),"licenseSha256":hashlib.sha256(raw).hexdigest() if raw else None})
binary=pathlib.Path(sys.executable).resolve()
print(json.dumps({"python":sys.version,"pythonBinarySha256":hashlib.sha256(binary.read_bytes()).hexdigest(),"nativePackages":packages}))
'''
    runtime = json.loads(subprocess.check_output(["docker", "run", "--rm", "--network", "none", "--entrypoint", "python", image["Id"], "-c", script]))
    if options.local:
        expected = json.loads(target.read_bytes())
        if runtime != expected["inventory"] or image["Config"]["User"] != "10001:10001":
            raise SystemExit("rebuilt_runtime_inventory_mismatch")
        local = root / ".work" / "runtime-image.json"
        local.parent.mkdir(exist_ok=True)
        local.write_bytes((json.dumps({"imageId": image["Id"], "inventorySha256": hashlib.sha256(json.dumps(runtime, sort_keys=True).encode()).hexdigest()}, indent=2) + "\n").encode())
        print("Pinned matching local rebuild; repository runtime lock unchanged")
        return
    record = {"schemaVersion": 1, "imageId": image["Id"], "platform": "linux/amd64",
              "baseImage": "python:3.12.14-slim-bookworm@sha256:392307d22300de8b5986851a12d9176dfc0fc073e65bf6523ebd7dcbeb23564e",
              "limits": {"wallSeconds": 240, "cpuSeconds": 300, "cpus": 2, "memoryBytes": 3 * 1024 ** 3,
                         "concurrency": 1, "pids": 64}, "inventory": runtime}
    target.write_bytes((json.dumps(record, ensure_ascii=True, indent=2) + "\n").encode())
    print("Recorded immutable runtime and", len(runtime["nativePackages"]), "native packages")


if __name__ == "__main__":
    main()
