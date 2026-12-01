from __future__ import annotations

import argparse
import hashlib
import json
import os
import sqlite3
import subprocess
import sys
from pathlib import Path
from typing import Any

ROOT: Path = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tests/Performance/Corpus'))
from text_paths import _RANGE_COPY_SOURCE


def invoke(binary: Path, work: Path, trace: str) -> dict[str, Any]:
    args: list[str] = [str(binary), '--no-config', '--color', 'never', '--telemetry-level', 'diagnostics', '--telemetry-db', trace, 'run', 'cohort.msync']
    result: subprocess.CompletedProcess[str] = subprocess.run(args, cwd=work, capture_output=True, text=True, timeout=60)
    return {'command': args, 'cwd': str(work), 'exit_code': result.returncode, 'stdout': result.stdout, 'stderr': result.stderr}


def trace_rows(path: Path) -> dict[str, Any]:
    with sqlite3.connect(path) as connection:
        return {
            'sessions': connection.execute('SELECT status,exporter_error FROM sessions').fetchall(),
            'spans': connection.execute("SELECT name,status FROM records WHERE kind='span'").fetchall(),
            'metrics': connection.execute('SELECT r.name,m.key,m.value_int FROM records r JOIN metrics m ON r.id=m.record_id').fetchall(),
            'errors': connection.execute('SELECT * FROM error_causes').fetchall(),
        }


def require_failure(result: dict[str, Any], work: Path, cause: str, program: str = _RANGE_COPY_SOURCE, trace_name: str = 'failure.sqlite') -> dict[str, Any]:
    line: int = program.splitlines().index('selected -> ./out/;') + 1
    assert result['exit_code'] == 1 and 'E0300' in result['stderr'], result
    assert f'cohort.msync:{line}:' in result['stderr'] and 'selected -> ./out/' in result['stderr'], result
    assert cause.casefold() in result['stderr'].casefold(), result
    trace: dict[str, Any] = trace_rows(work / trace_name)
    assert trace['sessions'] == [('complete', None)], trace
    assert ('hpir.effect.path_batch', 'error') in trace['spans'] and ('run', 'error') in trace['spans'], trace
    return trace


def verify_file(source: Path, target: Path) -> None:
    assert source.read_bytes() == target.read_bytes(), target
    before: os.stat_result = source.stat()
    after: os.stat_result = target.stat()
    assert (before.st_mode & 0o777, before.st_mtime_ns) == (after.st_mode & 0o777, after.st_mtime_ns), target


def failure_recovery(binary: Path, root: Path, kind: str, queued: bool) -> dict[str, Any]:
    work: Path = root / kind
    work.mkdir()
    source: Path = work / 'input'
    target: Path = work / 'out'
    source.mkdir(); target.mkdir()
    names: list[str] = [f'{index:03d}-可莉%\\.bin' for index in range(32)]
    for index, name in enumerate(names):
        path: Path = source / name
        path.write_bytes(bytes([index]) * (65537 if index == 31 else 65536 if index % 2 == 0 else 17))
        path.chmod(0o750 if index % 2 == 0 else 0o640)
        os.utime(path, ns=(1_700_000_000_123_456_789 + index,) * 2)
    (work / 'manifest.txt').write_text(''.join(name + '\n' for name in names))
    (work / 'cohort.msync').write_text(_RANGE_COPY_SOURCE)
    sentinel: Path = target / '.msync-unrelated'
    sentinel.write_bytes(b'receiver-owned')
    obstruction: Path = target / names[5]
    if kind == 'publication':
        obstruction.mkdir()
        (obstruction / 'receiver-owned').write_bytes(b'retain')
    else:
        (source / names[5]).chmod(0)
    try:
        failed: dict[str, Any] = invoke(binary, work, 'failure.sqlite')
        trace: dict[str, Any] = require_failure(failed, work, 'directory' if kind == 'publication' else 'denied')
        assert names[5] in failed['stderr'], failed
        for index in range(5):
            verify_file(source / names[index], target / names[index])
        for index in range(6 if kind == 'publication' else 5, 32):
            assert not (target / names[index]).exists(), target / names[index]
        assert sentinel.read_bytes() == b'receiver-owned'
        assert list(target.glob('.msync-*')) == [sentinel]
        if queued:
            metrics: list[tuple[str, str, int | None]] = trace['metrics']
            assert sum(name == 'file.sync.worker.start' and key == 'workers.capacity' and value == 4 for name, key, value in metrics) == 4, metrics
            assert ('file.sync.workers.stop', 'workers.count', 4) in metrics, metrics
            assert ('file.cohort.local', 'cohort.selected', 32) in metrics, metrics
    finally:
        if kind == 'source':
            (source / names[5]).chmod(0o640)
    if kind == 'publication':
        assert (obstruction / 'receiver-owned').read_bytes() == b'retain'
        (obstruction / 'receiver-owned').unlink(); obstruction.rmdir()
    recovery: dict[str, Any] = invoke(binary, work, 'recovery.sqlite')
    assert recovery['exit_code'] == 0 and recovery['stdout'] == '32\n' and recovery['stderr'] == '', recovery
    for name in names:
        verify_file(source / name, target / name)
    assert sentinel.read_bytes() == b'receiver-owned' and list(target.glob('.msync-*')) == [sentinel]
    return {'status': 'complete', 'failure': failed, 'failure_trace': trace, 'recovery': recovery, 'published_prefix_files': 5, 'recovered_files': 32}


def traversal(binary: Path, root: Path) -> dict[str, Any]:
    work: Path = root / 'traversal'
    work.mkdir()
    for name in ('input', 'out', 'external'):
        (work / name).mkdir()
    (work / 'input/gate').write_bytes(b'regular replacement')
    (work / 'external/later').write_bytes(b'not consumed after gate replacement')
    (work / 'out/gate').symlink_to('../external', target_is_directory=True)
    (work / 'input/alias').symlink_to('../out/gate', target_is_directory=True)
    (work / 'manifest.txt').write_text('gate\nalias/later\n')
    (work / 'cohort.msync').write_text(_RANGE_COPY_SOURCE)
    failed: dict[str, Any] = invoke(binary, work, 'failure.sqlite')
    trace: dict[str, Any] = require_failure(failed, work, 'later')
    assert (work / 'out/gate').read_bytes() == b'regular replacement'
    assert not (work / 'out/later').exists() and not list((work / 'out').glob('.msync-*'))
    return {'status': 'complete', 'failure': failed, 'failure_trace': trace, 'later_published': False}


def missing_traversal(binary: Path, root: Path, queued: bool) -> dict[str, Any]:
    work: Path = root / 'missing-traversal'
    work.mkdir()
    (work / 'incoming').mkdir(); (work / 'out').mkdir()
    source: Path = work / 'incoming/gate'
    source.write_bytes(b'published prefix')
    os.utime(source, ns=(1_700_000_000_123_456_789,) * 2)
    (work / 'bridge').symlink_to(work / 'out/gate', target_is_directory=True)
    program: str = 'let selected = $std::ranges::materialize([./incoming/gate, ./bridge/later.txt]);\nselected -> ./out/;\n'
    (work / 'cohort.msync').write_text(program)
    failed: dict[str, Any] = invoke(binary, work, 'failure.sqlite')
    trace: dict[str, Any] = require_failure(failed, work, 'Could not find a part of the path', program)
    assert any(cause[3] == 'System.IO.DirectoryNotFoundException' for cause in trace['errors']), trace
    verify_file(source, work / 'out/gate')
    assert not (work / 'out/later.txt').exists() and not list((work / 'out').glob('.msync-*'))
    if queued:
        with sqlite3.connect(work / 'failure.sqlite') as connection:
            assert connection.execute("SELECT r.status FROM records r JOIN attributes a ON a.record_id=r.id WHERE r.name='file.cohort.admission' AND a.key='cohort.decision' AND a.value='prefix_reobserve'").fetchall() == [('ok',)]
        assert ('file.cohort.local', 'cohort.probe_barriers', 1) in trace['metrics'], trace
    (work / 'out/gate').unlink()
    (work / 'out/first').mkdir()
    (work / 'incoming/first').write_bytes(b'blocked primary')
    primary_program: str = 'let selected = $std::ranges::materialize([./incoming/first, ./incoming/gate, ./bridge/later.txt]);\nselected -> ./out/;\n'
    (work / 'cohort.msync').write_text(primary_program)
    primary: dict[str, Any] = invoke(binary, work, 'primary.sqlite')
    primary_trace: dict[str, Any] = require_failure(primary, work, 'directory', primary_program, 'primary.sqlite')
    assert 'out/first' in primary['stderr'] and 'Cannot inspect' not in primary['stderr'], primary
    assert not (work / 'out/gate').exists() and not (work / 'out/later.txt').exists()
    assert not list((work / 'out').glob('.msync-*'))
    assert not any('later.txt' in cause[2] for cause in primary_trace['errors']), primary_trace
    return {'status': 'complete', 'failure': failed, 'failure_trace': trace, 'first_primary': primary, 'first_primary_trace': primary_trace}


def published_leaf(binary: Path, root: Path) -> dict[str, Any]:
    work: Path = root / 'published-leaf'
    work.mkdir()
    (work / 'incoming').mkdir(); (work / 'out').mkdir()
    source: Path = work / 'incoming/gate'
    source.write_bytes(b'newly available leaf')
    target: Path = work / 'out/gate'
    leaf: Path = work / 'leaf'
    leaf.symlink_to(target)
    (work / 'cohort.msync').write_text('let selected = $std::ranges::materialize([./incoming/gate, ./leaf]);\nselected -> ./out/;\n')
    result: dict[str, Any] = invoke(binary, work, 'success.sqlite')
    assert result['exit_code'] == 0 and result['stderr'] == '', result
    verify_file(source, target)
    installed: Path = work / 'out/leaf'
    assert os.readlink(installed) == str(target) and installed.read_bytes() == leaf.read_bytes() == b'newly available leaf'
    assert installed.lstat().st_mtime_ns == leaf.lstat().st_mtime_ns
    assert not list((work / 'out').glob('.msync-*'))
    return {'status': 'complete', 'success': result, 'trace': trace_rows(work / 'success.sqlite')}


def main() -> None:
    parser: argparse.ArgumentParser = argparse.ArgumentParser()
    parser.add_argument('--binary', type=Path, required=True)
    parser.add_argument('--work', type=Path, required=True)
    parser.add_argument('--queued', action='store_true')
    args: argparse.Namespace = parser.parse_args()
    binary: Path = args.binary.resolve()
    root: Path = args.work.resolve()
    assert root.is_relative_to(ROOT / '.temp') and not root.exists()
    root.mkdir(parents=True)
    result: dict[str, Any] = {'status': 'running', 'binary': str(binary), 'sha256': hashlib.sha256(binary.read_bytes()).hexdigest()}
    try:
        result['publication'] = failure_recovery(binary, root, 'publication', args.queued)
        result['source'] = failure_recovery(binary, root, 'source', args.queued)
        result['traversal'] = traversal(binary, root)
        result['missing_traversal'] = missing_traversal(binary, root, args.queued)
        result['published_leaf'] = published_leaf(binary, root)
        result['status'] = 'complete'
    except Exception as error:
        result['status'] = 'failed'
        result['failure'] = repr(error)
        raise
    finally:
        (root / 'result.json').write_text(json.dumps(result, indent=2) + '\n')
    print(root / 'result.json')


if __name__ == '__main__':
    main()
