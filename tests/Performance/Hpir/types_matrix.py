#!/usr/bin/env python3
"""Check and measure current source types across explicit guest execution engines."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import shutil
import sqlite3
import statistics
import subprocess
import sys
from collections.abc import Sequence
from contextlib import closing
from dataclasses import asdict, dataclass
from pathlib import Path
from time import perf_counter_ns
from typing import Any

from type_fixtures import TypeFixture, fixtures

ROOT: Path = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from journeys import Image, freeze

try:
    import resource
except ImportError:
    resource = None  # type: ignore[assignment]

MODES: tuple[str, ...] = ("off", "auto", "force", "llvm")
FLOW: dict[str, str] = {
    "vm.instruction": "hits",
    "vm.edge": "hits",
    "vm.call": "hits",
    "vm.native": "calls",
}
IDENTITY: set[str] = {
    "image.id",
    "function.id",
    "function.name",
    "instruction",
    "opcode",
    "source.file",
    "source.offset",
    "source.length",
    "target.function.id",
    "target.instruction",
    "native.binding",
    "native.name",
    "allocation.layout",
}


@dataclass(frozen=True)
class CliImage(Image):
    host: str | None = None
    hosting: str = "native-aot"


def freeze_cli(path: Path, name: str, work: Path, host: Path | None) -> CliImage:
    if path.suffix.lower() != ".dll":
        hosting = (
            "managed-apphost"
            if path.with_suffix(".runtimeconfig.json").is_file()
            else "native-aot"
        )
        return CliImage(**asdict(freeze(path, name, work)), hosting=hosting)
    if host is None:
        raise ValueError("A managed CLI DLL requires --dotnet HOST")
    target = work / "images" / name
    shutil.copytree(
        path.parent, target, ignore=shutil.ignore_patterns("*.pdb", "*.dbg")
    )
    executable = target / path.name
    version = subprocess.check_output(
        [str(host), str(executable), "--version"], text=True
    ).strip()
    payload = {
        file.relative_to(target).as_posix(): digest(file)
        for file in sorted(target.rglob("*"))
        if file.is_file()
    }
    return CliImage(
        name,
        str(executable),
        version,
        digest(executable),
        executable.stat().st_size,
        payload,
        None,
        str(host),
        "dotnet-dll",
    )


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def cpu_seconds() -> float | None:
    if resource is None:
        return None
    usage = resource.getrusage(resource.RUSAGE_CHILDREN)
    return usage.ru_utime + usage.ru_stime


class InvocationFailure(RuntimeError):
    def __init__(self, row: dict[str, Any]) -> None:
        super().__init__(
            f"Command failed its exit/stdout/stderr contract: {row['command']!r}"
        )
        self.row: dict[str, Any] = row


def invoke(
    image: CliImage,
    cwd: Path,
    arguments: Sequence[str],
    mode: str,
    fixture: TypeFixture,
    log: list[dict[str, Any]],
    expected: str | None = None,
    database: Path | None = None,
) -> dict[str, Any]:
    environment: dict[str, str] = dict(os.environ)
    environment.pop("MSYNC_JIT", None)
    if mode != "auto":
        environment["MSYNC_JIT"] = mode
    telemetry = (
        ["--no-telemetry"]
        if database is None
        else [
            "--telemetry-db",
            str(database),
            "--telemetry-level",
            "diagnostics" if mode == "llvm" else "instructions",
        ]
    )
    command: list[str] = [
        *([image.host] if image.host else []),
        image.executable,
        "--no-config",
        "--color",
        "never",
        *telemetry,
        *arguments,
    ]
    before_cpu: float | None = cpu_seconds()
    start: int = perf_counter_ns()
    try:
        result: subprocess.CompletedProcess[str] = subprocess.run(
            command,
            cwd=cwd,
            input=f"{fixture.size}\n",
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            timeout=180,
            env=environment,
        )
    except (subprocess.TimeoutExpired, OSError) as error:
        failed: dict[str, Any] = {
            "command": command,
            "cwd": str(cwd),
            "mode": mode,
            "error_type": type(error).__name__,
            "error": str(error),
        }
        if isinstance(error, subprocess.TimeoutExpired):
            failed.update(
                timeout_seconds=error.timeout,
                stdout=str(error.stdout or ""),
                stderr=str(error.stderr or ""),
            )
        log.append(failed)
        raise InvocationFailure(failed) from error
    elapsed_ms: float = (perf_counter_ns() - start) / 1e6
    after_cpu: float | None = cpu_seconds()
    row: dict[str, Any] = {
        "command": command,
        "cwd": str(cwd),
        "mode": mode,
        "exit_code": result.returncode,
        "stdout": result.stdout,
        "stderr": result.stderr,
        "wall_ms": elapsed_ms,
        "cpu_ms": (after_cpu - before_cpu) * 1000
        if before_cpu is not None and after_cpu is not None
        else None,
        "recording": database is not None,
    }
    log.append(row)
    if (
        result.returncode != 0
        or result.stderr
        or (expected is not None and result.stdout != expected)
    ):
        raise InvocationFailure(row)
    return row


def read_profile(path: Path, mode: str) -> dict[str, Any]:
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as sql:
        status = sql.execute("SELECT status,exporter_error FROM sessions").fetchall()
        if status != [("complete", None)]:
            raise RuntimeError(f"Incomplete profile at {path}: {status}")
        attributes: dict[int, dict[str, str]] = {}
        for record, key, value in sql.execute(
            "SELECT record_id,key,value FROM attributes"
        ):
            attributes.setdefault(record, {})[key] = value
        logical: list[tuple[str, tuple[tuple[str, str], ...], int]] = []
        for record, name, key, value in sql.execute(
            "SELECT r.id,r.name,m.key,m.value FROM records r JOIN metrics m ON r.id=m.record_id WHERE r.name IN ('vm.instruction','vm.edge','vm.call','vm.native')"
        ):
            if key == FLOW[name]:
                identity = tuple(
                    sorted(
                        (key, value)
                        for key, value in attributes.get(record, {}).items()
                        if key in IDENTITY
                    )
                )
                logical.append((name, identity, int(value)))
        if not logical:
            raise RuntimeError(f"Instruction profile has no logical guest flow: {path}")
        logical.sort()
        metrics: dict[str, int] = dict(
            sql.execute(
                "SELECT m.key,CASE WHEN INSTR(m.key,'peak')>0 THEN MAX(m.value_int) ELSE SUM(m.value_int) END FROM records r JOIN metrics m ON r.id=m.record_id WHERE r.name='vm.function' GROUP BY m.key"
            )
        )
        phases: list[dict[str, Any]] = [
            {"name": name, "status": status, "duration_ns": duration}
            for name, status, duration in sql.execute(
                "SELECT name,status,duration_ns FROM spans"
            )
        ]
        cache = [
            {"name": name, "attributes": attributes.get(record, {})}
            for record, name in sql.execute(
                "SELECT id,name FROM spans WHERE name LIKE 'hpir.llvm.cache.%'"
            )
        ]
    backend = any(
        values.get("jit.backend") == "llvm"
        or "machine.llvm" in values.get("dispatch.engine", "")
        for values in attributes.values()
    )
    if mode == "llvm" and not backend:
        raise RuntimeError(
            f"Requested llvm backend was not positively identified; refusing silent fallback: {path}"
        )
    if mode == "llvm" and metrics.get("machine_instructions", 0) == 0:
        raise RuntimeError(
            f"Requested llvm backend recorded no native guest work: {path}"
        )
    return {
        "database": str(path),
        "logical_flow": logical,
        "logical_flow_sha256": hashlib.sha256(
            json.dumps(logical, ensure_ascii=False).encode()
        ).hexdigest(),
        "metrics": metrics,
        "llvm_backend_confirmed": backend,
        "cache": cache,
        "phases": phases,
    }


def prepare(
    image: CliImage,
    fixture: TypeFixture,
    work: Path,
    stages: bool,
    log: list[dict[str, Any]],
) -> dict[str, Any]:
    work.mkdir(parents=True)
    source: Path = work / "control.msync"
    source.write_text(fixture.source, encoding="utf-8")
    invoke(
        image,
        work,
        ["compile", "-O2", source.name, "-o", "direct.mso"],
        "auto",
        fixture,
        log,
    )
    invoke(
        image,
        work,
        ["bind-ir", "direct.mso", "-o", "control.mexe"],
        "auto",
        fixture,
        log,
    )
    result: dict[str, Any] = {
        "source_sha256": digest(source),
        "mso_sha256": digest(work / "direct.mso"),
        "mexe_sha256": digest(work / "control.mexe"),
    }
    if not stages:
        return result
    commands: tuple[tuple[str, ...], ...] = (
        ("analyze", "control.msync", "-o", "control.mhir"),
        ("lower", "control.mhir", "-o", "lowered.mllvm"),
        ("optimize", "lowered.mllvm", "-O2", "-o", "optimized.mllvm"),
        ("codegen", "optimized.mllvm", "-o", "staged.mso"),
        ("bind", "staged.mso", "-o", "staged.mexe"),
    )
    for command in commands:
        invoke(image, work, command, "auto", fixture, log)
    invoke(image, work, ["run", "staged.mexe"], "off", fixture, log, fixture.expected)
    result["staged_mso_sha256"] = digest(work / "staged.mso")
    result["staged_mexe_sha256"] = digest(work / "staged.mexe")
    result["staged_oracle"] = "passed"
    return result


def summarize(values: list[float]) -> dict[str, Any]:
    return {
        "raw": values,
        "p50": statistics.median(values),
        "min": min(values),
        "max": max(values),
    }


def compare_flow(profiles: dict[str, dict[str, Any]], scope: str) -> None:
    control = profiles["off"]["logical_flow"]
    for mode, profile in profiles.items():
        if profile["logical_flow"] != control:
            before = {json.dumps(row, ensure_ascii=False) for row in control}
            after = {
                json.dumps(row, ensure_ascii=False) for row in profile["logical_flow"]
            }
            profile["flow_difference"] = {
                "only_off": sorted(before - after)[:16],
                "only_mode": sorted(after - before)[:16],
            }
            raise RuntimeError(
                f"Logical instruction/edge/call/native flow differs: {scope}/{mode}"
            )
    for profile in profiles.values():
        profile["logical_flow_records"] = len(profile.pop("logical_flow"))
        profile["differential"] = "identical to off on the same artifact"


def execute_case(
    images: list[CliImage],
    modes: dict[str, tuple[str, ...]],
    fixture: TypeFixture,
    work: Path,
    arguments: argparse.Namespace,
    log: list[dict[str, Any]],
    result: dict[str, Any],
) -> None:
    directories = {image.name: work / image.name for image in images}
    result["artifacts"] = {
        image.name: prepare(
            image, fixture, directories[image.name], arguments.stages, log
        )
        for image in images
    }
    route_names: tuple[str, ...] = (
        ("source", "object", "bound")
        if arguments.route == "all"
        else (arguments.route,)
    )
    result["routes"] = {}
    for route in route_names:
        row: dict[str, Any] = {"status": "running", "timings": {}, "profiles": {}}
        result["routes"][route] = row
        filename = {
            "source": "control.msync",
            "object": "direct.mso",
            "bound": "control.mexe",
        }[route]
        entries = [(image, mode) for image in images for mode in modes[image.name]]
        samples: dict[str, list[float]] = {
            f"{image.name}/{mode}": [] for image, mode in entries
        }
        cpus: dict[str, list[float]] = {key: [] for key in samples}
        for iteration in range(arguments.samples + arguments.warmups):
            start = iteration % len(entries)
            order = entries[start:] + entries[:start]
            if iteration // len(entries) % 2:
                order.reverse()
            for image, mode in order:
                directory = directories[image.name]
                cwd = work / "unrelated" if route == "bound" else directory
                cwd.mkdir(exist_ok=True)
                target = str(directory / filename)
                observation = invoke(
                    image, cwd, ["run", target], mode, fixture, log, fixture.expected
                )
                if iteration < arguments.warmups:
                    continue
                key = f"{image.name}/{mode}"
                samples[key].append(observation["wall_ms"])
                if observation["cpu_ms"] is not None:
                    cpus[key].append(observation["cpu_ms"])
        row["timings"] = {
            key: {
                "wall_ms": summarize(values),
                "cpu_ms": summarize(cpus[key]) if cpus[key] else None,
            }
            for key, values in samples.items()
        }
        for image in images:
            observed: dict[str, dict[str, Any]] = {}
            row["profiles"][image.name] = observed
            for mode in dict.fromkeys(("off", *modes[image.name])):
                directory = directories[image.name]
                database = directory / f"{route}-{mode}.sqlite"
                invoke(
                    image,
                    directory,
                    ["run", str(directory / filename)],
                    mode,
                    fixture,
                    log,
                    fixture.expected,
                    database,
                )
                observed[mode] = read_profile(database, mode)
            compare_flow(observed, f"{fixture.name}/{image.name}/{route}")
        row["status"] = "complete"
    result["detached"] = {}
    for image in images:
        directory = directories[image.name]
        (directory / "control.msync").rename(directory / "control.msync.saved")
        (directory / "direct.mso").rename(directory / "direct.mso.saved")
        cwd = work / "detached"
        cwd.mkdir(exist_ok=True)
        for mode in modes[image.name]:
            invoke(
                image,
                cwd,
                ["run", str(directory / "control.mexe")],
                mode,
                fixture,
                log,
                fixture.expected,
            )
        result["detached"][image.name] = "passed with original source/object absent"
    result["status"] = "complete"


def run(arguments: argparse.Namespace) -> int:
    work: Path = arguments.work.resolve()
    if not work.is_relative_to(ROOT / ".temp") or work.exists():
        raise ValueError("--work must be a new directory below repository-root .temp")
    work.mkdir(parents=True)
    report: dict[str, Any] = {
        "status": "running",
        "platform": platform.platform(),
        "measurement": "Fresh CLI invocations, recording disabled. Source includes compilation, object includes binding, bound includes startup/load/execution. OS and configured/default per-user code caches are preserved; no startup subtraction or in-process warm-state claim. Profiles use a separate observed-code identity and are not evidence of an unobserved timed cache hit; same-image logical flow must equal off.",
        "cache_configuration": {
            "requested": os.environ.get("MSYNC_JIT_CACHE"),
            "effective": "default-per-user"
            if not os.environ.get("MSYNC_JIT_CACHE", "").strip()
            else os.environ["MSYNC_JIT_CACHE"],
            "xdg_cache_home": os.environ.get("XDG_CACHE_HOME"),
        },
        "configuration": {
            key: str(value) if isinstance(value, Path) else value
            for key, value in vars(arguments).items()
        },
        "cases": [],
        "invocations": [],
        "images": [],
    }
    output = work / "result.json"
    try:
        selected = [("baseline", arguments.baseline)] if arguments.baseline else []
        selected.append(("current", arguments.binary))
        host = arguments.dotnet.resolve() if arguments.dotnet else None
        images = [
            freeze_cli(path.resolve(), name, work, host) for name, path in selected
        ]
        report["images"] = [asdict(image) for image in images]
        modes = {
            image.name: tuple(
                dict.fromkeys(
                    arguments.baseline_mode
                    or arguments.mode
                    or ("off", "auto", "force")
                )
            )
            if image.name == "baseline"
            else tuple(dict.fromkeys(arguments.mode or ("off", "auto", "force")))
            for image in images
        }
        for fixture in fixtures(arguments.size):
            if arguments.case and fixture.name not in arguments.case:
                continue
            row: dict[str, Any] = {
                "case": fixture.name,
                "size": fixture.size,
                "expected_stdout": fixture.expected,
                "status": "running",
            }
            report["cases"].append(row)
            if fixture.platform == "posix" and os.name == "nt":
                row.update(
                    status="unsupported",
                    reason="Real /bin/sh Process fixture requires POSIX",
                )
                continue
            execute_case(
                images,
                modes,
                fixture,
                work / fixture.name,
                arguments,
                report["invocations"],
                row,
            )
            output.write_text(
                json.dumps(report, indent=2, ensure_ascii=False) + "\n",
                encoding="utf-8",
            )
            print(
                f"PASS {fixture.name}: exact oracle, logical flow and detached execution",
                flush=True,
            )
        report["frozen_payloads_unchanged"] = all(
            digest(Path(image.executable).parent / relative) == expected
            for image in images
            for relative, expected in image.payload_sha256.items()
        )
        if not report["frozen_payloads_unchanged"]:
            raise RuntimeError("A frozen product payload changed during measurement")
        report["status"] = "complete"
        return 0
    except Exception as error:
        report.update(status="failed", error=str(error))
        if isinstance(error, InvocationFailure):
            report["failure"] = error.row
        raise
    finally:
        output.write_text(
            json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
        )
        print(output, flush=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument(
        "--dotnet",
        type=Path,
        help="Host for managed CLI DLL acceptance; not Native AOT performance evidence",
    )
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--mode", choices=MODES, action="append")
    parser.add_argument("--baseline-mode", choices=MODES, action="append")
    parser.add_argument(
        "--case", choices=[fixture.name for fixture in fixtures(1)], action="append"
    )
    parser.add_argument(
        "--route", choices=("source", "object", "bound", "all"), default="bound"
    )
    parser.add_argument("--size", type=int, default=32768)
    parser.add_argument("--samples", type=int, default=5)
    parser.add_argument("--warmups", type=int, default=1)
    parser.add_argument(
        "--stages",
        action="store_true",
        help="Also exercise analyze/lower/optimize/codegen/bind with the same oracle",
    )
    options = parser.parse_args()
    if options.size < 1 or options.samples < 1 or options.warmups < 0:
        parser.error("size/samples must be positive and warmups nonnegative")
    raise SystemExit(run(options))


if __name__ == "__main__":
    main()
