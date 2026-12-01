"""Check lazy line-to-Path snapshots and detached cohort transfers."""

from __future__ import annotations

import argparse
import json
import subprocess
import tempfile
from pathlib import Path
from typing import Any

SOURCE = '''let io = $std::io;
let fs = $std::fs;
let ranges = $std::ranges;
let mapped = 0;
let tested = 0;
let paths = ranges::transform(io::read_lines(./manifest.txt), fn(row: String) {
    mapped = mapped + 1;
    ./input / row
});
let filtered = ranges::filter(paths, fn(path: Path) {
    tested = tested + 1;
    fs::is_regular_file(path)
});
io::println(mapped as String);
let selected = ranges::materialize(ranges::take(filtered, LIMIT));
io::println(mapped as String);
io::println(tested as String);
io::println(ranges::size(selected) as String);
selected -> ./output/;
'''


def command(binary: tuple[str, ...], cwd: Path, *args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run((*binary, '--no-config', *args), cwd=cwd, text=True, encoding='utf-8',
                          capture_output=True, timeout=30, check=False)


def require_success(run: subprocess.CompletedProcess[str], stdout: str | None = None) -> None:
    if run.returncode != 0 or run.stderr or stdout is not None and run.stdout != stdout:
        raise AssertionError(f'expected success {stdout!r}: {run!r}')


def rows(work: Path) -> dict[str, bytes]:
    (work / 'input').mkdir()
    data = {f'part-{i:02}-𐐀.txt': f'payload/{i}\n'.encode() for i in range(40)}
    for name, body in data.items():
        (work / 'input' / name).write_bytes(body)
    lines = [line for name in data for line in (name, f'missing-{name}')]
    (work / 'manifest.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    return data


def verify_copy(work: Path, data: dict[str, bytes]) -> None:
    actual = {file.name: file.read_bytes() for file in (work / 'output').iterdir()}
    if actual != dict(list(data.items())[:35]):
        raise AssertionError(f'selected Paths changed: {list(actual)}')
    for file in (work / 'output').iterdir():
        file.unlink()
    (work / 'output').rmdir()


def iterate(binary: tuple[str, ...], work: Path, data: dict[str, bytes], level: int) -> None:
    source = SOURCE.split('io::println(mapped as String);', 1)[0] + '''
for path in ranges::take(filtered, 3) {
    io::println($std::path::filename(path) as String);
};
io::println(mapped as String);
io::println(tested as String);
'''
    (work / 'iterate.msync').write_text(source, encoding='utf-8')
    expected = '\n'.join([*list(data)[:3], '5', '5', ''])
    require_success(command(binary, work, '--no-telemetry', f'-O{level}', 'run', 'iterate.msync'), expected)


def records(path: Path) -> list[dict[str, Any]]:
    return [json.loads(line) for line in path.read_text(encoding='utf-8').splitlines()]


def exercise(binary: tuple[str, ...], root: Path, level: int) -> None:
    work = root / f'o{level}'
    work.mkdir()
    data = rows(work)
    iterate(binary, work, data, level)
    expected = '0\n69\n69\n35\n'
    (work / 'pipeline.msync').write_text(SOURCE.replace('LIMIT', '35'), encoding='utf-8')
    require_success(command(binary, work, '--no-telemetry', f'-O{level}', 'run', 'pipeline.msync'), expected)
    verify_copy(work, data)
    require_success(command(binary, work, '--no-telemetry', f'-O{level}', 'compile', 'pipeline.msync', '-o', 'pipeline.mso'))
    require_success(command(binary, work, '--no-telemetry', 'bind-ir', 'pipeline.mso', '-o', 'pipeline.mexe'))
    (work / 'pipeline.msync').rename(work / 'source.removed')
    for artifact in ('pipeline.mso', 'pipeline.mexe'):
        require_success(command(binary, work, '--telemetry-level', 'diagnostics', '--trace', artifact + '.jsonl',
                                'run-ir', artifact), expected)
        verify_copy(work, data)
        trace = records(work / (artifact + '.jsonl'))
        growth = [row for row in trace if row.get('name') == 'hpir.range.materialize.grow']
        expected_growth = [(48, 16, 0), (48, 32, 768), (48, 64, 1536)]
        observed = [(r['metrics'].get('element.bytes'), r['metrics'].get('capacity.items'),
                     r['metrics'].get('copied.bytes')) for r in growth]
        if observed != expected_growth or any(r['status'] != 'ok' for r in growth):
            raise AssertionError(f'incorrect typed growth: {observed!r}')
        [transfer] = [row for row in trace if row.get('name') == 'hpir.effect.path_snapshot']
        metrics = transfer['metrics']
        if metrics['paths.copied'] != 35 or not 1 <= metrics['anchors.materialized'] <= 2:
            raise AssertionError(f'path projection did not share unchanged anchors: {metrics!r}')


def failures(binary: tuple[str, ...], root: Path) -> None:
    work = root / 'failure'
    work.mkdir()
    source = work / 'pipeline.msync'
    source.write_text(SOURCE.replace('LIMIT', '0'), encoding='utf-8')
    require_success(command(binary, work, '--no-telemetry', 'run', source.name), '0\n0\n0\n0\n')
    if (work / 'output').exists():
        raise AssertionError('empty selection performed a transfer')
    source.write_text(SOURCE.replace('LIMIT', '35'), encoding='utf-8')
    denied = command(binary, work, '--telemetry-level', 'diagnostics', '--trace', 'failure.jsonl', 'run', source.name)
    if denied.returncode != 1 or 'E0300' not in denied.stderr or 'manifest.txt' not in denied.stderr or 'pipeline.msync' not in denied.stderr:
        raise AssertionError(f'failure lost its source or concrete read cause: {denied!r}')
    events = records(work / 'failure.jsonl')
    if not any(row.get('name') == 'hpir.text_range.next' and row.get('status') == 'error' for row in events):
        raise AssertionError('the owning read phase did not report failure')
    data = rows(work)
    require_success(command(binary, work, '--no-telemetry', 'run', source.name), '0\n69\n69\n35\n')
    verify_copy(work, data)
    for subdir in ('one', 'two'):
        (work / 'input' / subdir).mkdir()
        (work / 'input' / subdir / 'duplicate.txt').write_text(subdir, encoding='utf-8')
    (work / 'manifest.txt').write_text('one/duplicate.txt\ntwo/duplicate.txt\n', encoding='utf-8')
    collision = command(binary, work, '--telemetry-level', 'diagnostics', '--trace', 'collision.jsonl',
                        'run', source.name)
    if collision.returncode != 1 or 'E0300' not in collision.stderr or 'duplicate.txt' not in collision.stderr \
            or 'selected -> ./output/' not in collision.stderr or (work / 'output').exists():
        raise AssertionError(f'collision lost cause, excerpt, or atomic admission: {collision!r}')
    if not any(row.get('name') == 'hpir.effect.path_batch' and row.get('status') == 'error'
               for row in records(work / 'collision.jsonl')):
        raise AssertionError('the owning Path cohort did not report collision failure')


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('binary', type=Path)
    parser.add_argument('--host', type=Path, help='Run a managed build via this dotnet host')
    parser.add_argument('--level', type=int, action='append', choices=range(4))
    parser.add_argument('--work', type=Path, default=Path('.temp'))
    args = parser.parse_args()
    binary: tuple[str, ...] = (str(args.binary.resolve()),)
    if args.host is not None:
        binary = (str(args.host.resolve()), *binary)
    args.work.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='path-text-pipeline-', dir=args.work.resolve()) as temp:
        root = Path(temp)
        for level in args.level or range(4):
            exercise(binary, root, level)
        failures(binary, root)
    print('PASS lazy Path pipeline, typed growth, detached copies, empty input and failure/recovery')


if __name__ == '__main__':
    main()
