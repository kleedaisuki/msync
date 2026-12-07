#!/usr/bin/env python3
"""Exercise native archive lists, shell-line selections, backpressure and recovery."""

from __future__ import annotations

import argparse
import shlex
import sqlite3
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tests/support"))
from ssh_fixture import Fixture, lines


class FaultFixture(Fixture):
    def write_wrappers(self) -> None:
        super().write_wrappers()
        remote = self.root / "remote-bin"
        remote.mkdir()
        tar = remote / "tar"
        tar.write_text(
            "#!/bin/sh\n"
            f"if [ -e {shlex.quote(str(self.root / 'missing-tar'))} ]; then "
            f'exec {shlex.quote(str(self.root / "absent-tar"))} "$@"; fi\n'
            'exec /usr/bin/tar "$@"\n'
        )
        tar.chmod(0o700)
        dispatch = self.root / "dispatch"
        dispatch.write_text(
            f'#!/bin/sh\nexport PATH={shlex.quote(str(remote))}:"$PATH"\n'
            'exec /bin/sh -c "$SSH_ORIGINAL_COMMAND"\n'
        )
        dispatch.chmod(0o700)
        with (self.root / "sshd_config").open("a") as config:
            config.write(f"ForceCommand {dispatch}\n")


def run(
    binary: Path, fixture: Fixture, script: str, phase: str
) -> subprocess.CompletedProcess[bytes]:
    (fixture.root / "run.msync").write_text(script)
    return subprocess.run(
        [
            binary,
            "--no-config",
            "--telemetry-level",
            "diagnostics",
            "--telemetry-db",
            fixture.root / f"{phase}.sqlite",
            "run",
            "run.msync",
        ],
        env=fixture.environment(),
        cwd=fixture.root,
        capture_output=True,
        timeout=120,
        check=False,
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("binary", type=Path)
    binary: Path = parser.parse_args().binary.resolve()
    with FaultFixture(ROOT / ".temp/selector-journey") as fixture:
        fixture.config.write_text(
            fixture.config.read_text().replace(
                "Host Perf_Fixture\n", "Host Perf_Fixture Other_Peer\n"
            )
        )
        src = fixture.root / "source"
        src.mkdir()
        names = [
            "--.pick",
            "tail\n尾%0A.pick",
            r"slash\r.pick",
            "prefix=MSYNC-END.pick",
            "space \r.pick",
        ]
        for name in names:
            (src / name).write_bytes(name.encode())
        (src / "link.pick").symlink_to(names[1])
        (src / "directory.pick").mkdir()
        (src / "directory.pick" / "inside").write_bytes(b"nested")
        (src / "skipped").write_bytes(b"skip")
        intro = "let peer = ssh://Perf_Fixture; let other = ssh://Other_Peer;\n"
        for phase in ("download", "same", "relay", "empty"):
            target = fixture.root / phase
            target.mkdir()
            (target / "receiver-only").write_bytes(b"keep")
            destination = (
                f'(peer @ "{target}/")'
                if phase == "same"
                else f'(other @ "{target}/")'
                if phase == "relay"
                else "./" + phase + "/"
            )
            pattern = "^nevermatches$" if phase == "empty" else r"(?s)^.*\.pick$"
            before = len(lines(fixture.calls))
            proc = run(
                binary,
                fixture,
                intro + f'(peer @ "{src}"/<{pattern}>) -> {destination};\n',
                phase,
            )
            assert proc.returncode == 0 and not proc.stderr, (phase, proc.stderr)
            assert len(lines(fixture.calls)) - before == (2 if phase == "relay" else 1)
            assert (target / "receiver-only").read_bytes() == b"keep"
            if phase == "empty":
                assert list(target.iterdir()) == [target / "receiver-only"]
            else:
                assert all(
                    (target / name).read_bytes() == name.encode() for name in names
                )
                assert (target / "link.pick").readlink() == Path(names[1])
                assert (target / "directory.pick" / "inside").read_bytes() == b"nested"
                assert not (target / "skipped").exists()
            with sqlite3.connect(fixture.root / f"{phase}.sqlite") as db:
                rows = db.execute(
                    "SELECT value FROM attributes JOIN spans ON id=record_id "
                    "WHERE name='transport.selection.write_names' AND status='ok' AND key='selection.framing'"
                ).fetchall()
                assert rows == [
                    ("shell_lines" if phase == "same" else "nul_tar_list",)
                ], rows

        busy = fixture.root / "busy"
        busy.mkdir()
        for i in range(768):
            (busy / (f"{i:04d}_" + "x" * 140)).write_bytes(i.to_bytes(2) * 4096)
        script = intro + f'(peer @ "{busy}"/<^.+$>) -> ./busy-out/;\n'
        result = run(binary, fixture, script, "backpressure")
        assert result.returncode == 0 and not result.stderr, result.stderr
        for path in busy.iterdir():
            assert (
                path.read_bytes()
                == (fixture.root / "busy-out" / path.name).read_bytes()
            )

        fault = fixture.root / "missing-tar"
        fault.touch()
        remote_failure = run(binary, fixture, script, "tar-failed")
        fault.unlink()
        error = remote_failure.stderr.decode()
        assert (
            remote_failure.returncode == 1
            and "absent-tar" in error
            and "error[E0300]" in error
            and "run.msync:2:" in error
        ), error
        with sqlite3.connect(fixture.root / "tar-failed.sqlite") as db:
            assert (
                db.execute(
                    "SELECT count(*) FROM error_causes JOIN spans ON id=record_id "
                    "WHERE name='transport.selection.retire_failure' AND status='error' "
                    "AND message LIKE '%absent-tar%'"
                ).fetchone()[0]
                > 0
            ), error

        (src / "bad.fail").write_bytes(b"new")
        old = fixture.root / "conflict/bad.fail"
        old.mkdir(parents=True)
        (old / "owned").write_bytes(b"old")
        script = intro + f'(peer @ "{src}"/<^bad\\.fail$>) -> ./conflict/;\n'
        proc = run(binary, fixture, script, "conflict")
        error = proc.stderr.decode()
        assert (
            proc.returncode == 1 and "error[E0300]" in error and "run.msync:2:" in error
        )
        assert (
            "Is a directory" in error
            and "bad.fail" in error
            and "(peer @" in error
            and "^" in error
        ), error
        assert (old / "owned").read_bytes() == b"old"
        assert not list(old.parent.glob(".msync-*"))
        with sqlite3.connect(fixture.root / "conflict.sqlite") as db:
            assert db.execute(
                "SELECT count(*) FROM spans WHERE name='file.publish' AND status='error'"
            ).fetchone() == (1,)
        (old / "owned").unlink()
        old.rmdir()
        retry = run(binary, fixture, script, "retry")
        assert retry.returncode == 0 and old.read_bytes() == b"new", retry.stderr
    print(
        "PASS OpenSSH selector: download/same-peer/relay/empty, literal paths, duplex pressure, E0300 and retry."
    )


if __name__ == "__main__":
    main()
