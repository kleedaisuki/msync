#!/usr/bin/env python3
"""Recover a verified target LLVM runtime from an earlier main package job."""

from __future__ import annotations

import argparse
import json
import subprocess
import tempfile
import time
from pathlib import Path
from typing import Any

import llvm_runtime as llvm
from audit_payloads import archive_files, audit_native

PLATFORMS = {"linux-x64": "linux-x86_64", "win-x64": "windows-x86_64"}


def api(repository: str, suffix: str) -> dict[str, Any]:
    result: dict[str, Any] = json.loads(
        subprocess.check_output(["gh", "api", f"repos/{repository}/{suffix}"])
    )
    return result


def wait_for_package(repository: str, run_id: int, platform: str, artifact: str) -> bool:
    deadline = time.monotonic() + 15 * 60
    reported = False
    while True:
        jobs = api(repository, f"actions/runs/{run_id}/jobs?per_page=100")["jobs"]
        job = next((job for job in jobs if job["name"].startswith("native (")
                    and job["name"].endswith(f", {platform})")), None)
        if job is None:
            return False
        if any(step["name"] == "Build and exercise Native AOT portable payload"
               and step["conclusion"] == "success" for step in job["steps"]):
            artifacts = api(repository, f"actions/runs/{run_id}/artifacts?per_page=100")["artifacts"]
            if any(item["name"] == artifact and not item["expired"] for item in artifacts):
                return True
        if job["status"] == "completed" or time.monotonic() >= deadline:
            return False
        if not reported:
            print(f"Waiting for the active {platform} package from run {run_id}.", flush=True)
            reported = True
        time.sleep(30)


def seed(repository: str, run_id: int, rid: str, output: Path) -> None:
    run = api(repository, f"actions/runs/{run_id}")
    if run["head_branch"] != "main" or run["event"] not in ("push", "workflow_dispatch") or (
        str(run["path"]).split("@", 1)[0] != ".github/workflows/release.yml"
    ):
        raise ValueError(f"{run_id} is not a trusted main release-package run")

    platform = PLATFORMS[rid]
    artifact = f"release-{platform}"
    if not wait_for_package(repository, run_id, platform, artifact):
        print(f"No verified {platform} package from run {run_id}; LLVM will build from source.")
        return

    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="llvm-seed-", dir=output.parent) as temp:
        work = Path(temp)
        subprocess.run(["gh", "run", "download", str(run_id), "--repo", repository,
                        "--dir", str(work), "--name", artifact], check=True)
        windows = rid == "win-x64"
        suffix = "zip" if windows else "tar.gz"
        (package,) = work.glob(f"msync-*-{platform}.{suffix}")
        report = audit_native(package, {}, windows)
        members = archive_files(package)
        notices = f"share/doc/msync/native-dependencies/llvm-{llvm.VERSION}"
        names = {
            llvm.FILENAMES[rid]: f"bin/{llvm.FILENAMES[rid]}",
            llvm.RECEIPT: f"bin/{llvm.RECEIPT}",
            "LLVM-LICENSE.txt": f"{notices}/LICENSE.txt",
            llvm.NOTICES: f"{notices}/THIRD_PARTY_NOTICES.txt",
        }
        staged = work / "runtime"
        staged.mkdir()
        for name, member in names.items():
            (staged / name).write_bytes(members[member])
        llvm.verify(staged, rid, load=True)
        staged.rename(output)
    print(f"Verified {rid} LLVM from trusted release run {run_id}: {report['llvm_sha256']}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository", required=True)
    parser.add_argument("--run", required=True, type=int)
    parser.add_argument("--rid", required=True, choices=PLATFORMS)
    arguments = parser.parse_args()
    seed(arguments.repository, arguments.run, arguments.rid,
         llvm.ROOT / "artifacts/native/llvm" / llvm.VARIANT / arguments.rid)


if __name__ == "__main__":
    main()
