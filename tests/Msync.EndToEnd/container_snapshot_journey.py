#!/usr/bin/env python3
"""Check eager container membership snapshots, element identity and policy effects."""

from __future__ import annotations

import argparse
import json
import tempfile
from pathlib import Path

from ordered_lookup_journey import ROOT, execute

CASES: dict[str, tuple[str, bytes]] = {
    "set-number": (
        """let Set = CONTAINERS::Set;
let self = Set::new(Number);
let empty = Set::snapshot(self);
$std::io::println(($std::ranges::size(empty) == 0
    and decltype($std::ranges::front(empty)) is Number) as String);
for key in [3, 1, 2] { Set::insert(self, key); };
let saved = Set::snapshot(self);
let alias = self;
Set::clear(alias);
for key in saved { $std::io::println(key as String); };
$std::io::println($std::ranges::size(Set::snapshot(self)) as String);
""",
        b"true\n1\n2\n3\n0\n",
    ),
    "set-string-policy": (
        """let Set = CONTAINERS::Set;
let calls = 0;
let order = object { Self: String, sample: "", less: fn(a: String, b: String) -> Bool {
    global calls;
    calls = calls + 1;
    $std::string::to_lowercase(a) < $std::string::to_lowercase(b)
} };
let self = Set::with_policy(String, order);
for key in ["bravo", "ALPHA", "alpha"] { Set::insert(self, key); };
let before = calls;
let saved = Set::snapshot(self);
Set::clear(self);
$std::io::println($std::string::join(saved, ","));
$std::io::println((before == calls) as String);
""",
        b"ALPHA,bravo\ntrue\n",
    ),
    "set-object-alias": (
        """let Set = CONTAINERS::Set;
let first = object { rank: 1, label: "before" };
let second = object { rank: 2, label: "second" };
let order = object { Self: decltype(first), sample: first,
    less: fn(a, b) -> Bool { a::rank < b::rank } };
let self = Set::with_policy(decltype(first), order);
Set::insert(self, second);
Set::insert(self, first);
let saved = Set::snapshot(self);
Set::clear(self);
first::label = "after";
$std::io::println($std::ranges::front(saved)::label);
$std::io::println(($std::ranges::size(saved) == 2 and Set::is_empty(self)) as String);
""",
        b"after\ntrue\n",
    ),
    "bplus-number": (
        """let Tree = CONTAINERS::BPlusTree;
let self = Tree::of_types(Number, Number);
$std::io::println($std::ranges::size(Tree::entries(self)) as String);
Tree::insert(self, 1, 10);
Tree::insert(self, 2, 20);
let saved = Tree::entries(self);
let first = $std::ranges::front(saved);
first::value = 99;
let original? = Tree::get(self, 1);
if original is not null {
    let value? = original::value;
    if value is not null { $std::io::println(value as String); };
};
Tree::clear(self);
for item in saved {
    let value? = item::value;
    if value is not null { $std::io::println(value as String); };
};
$std::io::println(($std::ranges::size(saved) == 2 and Tree::is_empty(self)) as String);
""",
        b"0\n10\n99\n20\ntrue\n",
    ),
    "bplus-object-alias": (
        """let Tree = CONTAINERS::BPlusTree;
let row = object { label: "before" };
let Row = decltype(row);
let self = Tree::new(0, row);
Tree::insert(self, 1, row);
let saved = Tree::entries(self);
Tree::clear(self);
row::label = "after";
let entry = $std::ranges::front(saved);
let value? = entry::value;
if value is not null {
    let typed = value as Row;
    $std::io::println(typed::label);
};
$std::io::println(($std::ranges::size(saved) == 1 and Tree::is_empty(self)) as String);
""",
        b"after\ntrue\n",
    ),
}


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
        prefix="container-snapshot-", dir=ROOT / ".temp"
    ) as work:
        for name, (source, expected) in CASES.items():
            selected = source.replace(
                "CONTAINERS::", "" if definitions else "$std::containers::"
            )
            for level, stage in ((0, "source"), (2, "object"), (2, "bound")):
                execute(
                    binary,
                    Path(work) / name / stage,
                    definitions + "\n" + selected,
                    expected,
                    level,
                    stage,
                )
                results.append(
                    {"case": name, "level": level, "stage": stage, "status": "complete"}
                )
    rendered = json.dumps({"status": "complete", "journeys": results}, indent=2) + "\n"
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(rendered, encoding="utf-8")
    print(rendered, end="")


if __name__ == "__main__":
    main()
