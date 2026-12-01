#!/usr/bin/env python3
"""Check ordered lookup and bounded linked-page search against a Python map."""

from __future__ import annotations

import argparse
import json
import tempfile
from pathlib import Path

from btree_bplus_journey import trace
from stdlib_experience_journey import accept, invoke

ROOT: Path = Path(__file__).resolve().parents[2]


def program(family: str, definitions: str) -> tuple[str, bytes]:
    mutations, final = trace()
    commands = ",\n".join(
        f"object {{ add: {str(item.insert).lower()}, key: {item.key}, value: {item.value} }}"
        for item in mutations
    )
    expected: list[str] = []
    for item in mutations:
        expected.extend(
            (
                str(item.changed).lower(),
                str(item.size),
                str(item.present).lower(),
                str(item.current) if item.present else "missing",
            )
        )
    expected.extend(
        (
            ",".join(f"{key}:{final[key]}" for key in sorted(final)),
            ",".join(f"{key}:{final[key]}" for key in sorted(final) if 23 <= key < 57),
            "0",
            "9",
            "2",
            "true",
            "false",
            "true",
            "false",
            "true",
        )
    )
    selected = family if definitions else f"$std::containers::{family}"
    source = (
        definitions
        + f"\nlet Tree = {selected};\n"
        + """
let tree = Tree::of_types(Number, Number);
let alias = tree;
for step in [COMMANDS] {
    let changed = if step::add { Tree::insert(alias, step::key, step::value) }
        else { Tree::remove(alias, step::key) };
    $std::io::println(changed as String);
    $std::io::println(Tree::size(tree) as String);
    $std::io::println(Tree::contains(tree, step::key) as String);
    let value? = Tree::get(tree, step::key);
    $std::io::println(if value is null { "missing" } else { value::value as String });
};
fn text(value?) { if value is null { "null" } else { value as String } };
fn entries(values: Range) {
    $std::string::join($std::ranges::map(values, fn(entry) {
        $std::string::concat($std::string::concat(text(entry::key), ":"), text(entry::value))
    }), ",")
};
let saved = Tree::range(tree, 23, 57);
$std::io::println(entries(Tree::entries(tree)));
Tree::clear(alias);
$std::io::println(entries(saved));
$std::io::println(Tree::size(tree) as String);
let folded = Tree::with_policy("", 0, object {
    sample: "",
    less: fn(left: String, right: String) {
        $std::string::to_lowercase(left) < $std::string::to_lowercase(right)
    }
});
Tree::insert(folded, "Alpha", 1);
Tree::insert(folded, "ALPHA", 9);
Tree::insert(folded, "beta", 2);
let found? = Tree::get(folded, "alpha");
if found is not null { $std::io::println(found::value as String); };
$std::io::println(Tree::size(folded) as String);
$std::io::println(Tree::contains(folded, "BeTa") as String);
$std::io::println(Tree::contains(folded, "absent") as String);
let ieee = Tree::of_types(Number, Number);
Tree::insert(ieee, -0, 1);
Tree::insert(ieee, 0, 2);
Tree::insert(ieee, 0/0, 3);
$std::io::println((Tree::contains(ieee, -0) and Tree::contains(ieee, 0/0)
    and Tree::size(ieee) == 2) as String);
$std::io::println(Tree::contains(ieee, 99) as String);
""".replace("COMMANDS", commands)
    )
    chain = "_Chain" if definitions else "$std::containers::_Chain"
    source += (
        f"\nlet Chain = {chain};\n"
        + """
let chain = Chain::empty(Number);
for i in $std::ranges::iota(0, 17) { Chain::push(chain, i); };
let valid = true;
for i in $std::ranges::iota(0, 17) {
    if Chain::get(chain, i) != i { valid = false; };
};
if Chain::at(chain, -1) is not null or Chain::at(chain, 17) is not null
    or Chain::at(chain, 0.5) is not null or Chain::at(chain, 0/0) is not null
    or Chain::at(chain, 1/0) is not null { valid = false; };
if Chain::get(chain, -0) != 0 { valid = false; };
for i in $std::ranges::iota(0, 17) {
    if Chain::remove(chain, 0) != i { valid = false; };
};
$std::io::println((valid and Chain::size(chain) == 0) as String);
"""
    )
    return source, ("\n".join(expected) + "\n").encode()


def execute(
    binary: Path, directory: Path, source: str, expected: bytes, level: int, stage: str
) -> None:
    directory.mkdir(parents=True)
    path = directory / "lookup.msync"
    path.write_text(source, encoding="utf-8")
    if stage == "source":
        result = invoke(binary, directory, "run", str(path), f"-O{level}")
    else:
        image = path.with_suffix(".mso")
        accept(
            invoke(
                binary, directory, "compile", str(path), "-o", str(image), f"-O{level}"
            ),
            "compile",
        )
        if stage == "bound":
            bound = image.with_suffix(".mexe")
            accept(
                invoke(binary, directory, "bind-ir", str(image), "-o", str(bound)),
                "bind",
            )
            image.unlink()
            image = bound
        path.unlink()
        launch = directory / "source-free"
        launch.mkdir()
        result = invoke(
            binary, launch if stage == "bound" else directory, "run-ir", str(image)
        )
    accept(result, stage)
    assert result.stdout.encode() == expected, (
        level,
        stage,
        result.stdout[-800:],
        expected[-800:],
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--definitions", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    binary = args.binary.resolve(strict=True)
    definitions = (
        args.definitions.read_text(encoding="utf-8") if args.definitions else ""
    )
    results: list[dict[str, object]] = []
    with tempfile.TemporaryDirectory(
        prefix="ordered-lookup-", dir=ROOT / ".temp"
    ) as work:
        for family in ("BTree", "BPlusTree"):
            source, expected = program(family, definitions)
            for level, stage in ((0, "source"), (2, "object"), (2, "bound")):
                execute(
                    binary, Path(work) / family / stage, source, expected, level, stage
                )
                results.append(
                    {
                        "family": family,
                        "level": level,
                        "stage": stage,
                        "mutations": len(trace()[0]),
                        "status": "complete",
                    }
                )
    rendered = json.dumps({"status": "complete", "journeys": results}, indent=2) + "\n"
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(rendered, encoding="utf-8")
    print(rendered, end="")


if __name__ == "__main__":
    main()
