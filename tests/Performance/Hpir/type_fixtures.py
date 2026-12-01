"""Current source-type journeys with independent arithmetic/text oracles."""

from __future__ import annotations

from dataclasses import dataclass


@dataclass(frozen=True)
class TypeFixture:
    name: str
    source: str
    expected: str
    size: int
    platform: str = "all"


HEADER: str = """let line? = $std::io::read_line();
let limit = if line is null { 0 } else { line as Number };
"""


def loop(body: str, setup: str = "", result: str = "total") -> str:
    return (
        HEADER
        + setup
        + "\nlet total = 0;\nlet i = 0;\nloop {\n"
        + "    if i >= limit { break; };\n"
        + body
        + "\n    i = i + 1;\n};\n"
        + f"$std::io::println({result} as String);\n"
    )


def fixtures(size: int) -> tuple[TypeFixture, ...]:
    number = 1
    for _ in range(size):
        number = (number * 17 + 3) % 1_000_003
    number_source = loop(
        "    total = step(total);",
        "fn step(n: Number) -> Number { (n * 17 + 3) % 1000003 };\n",
        "total",
    )
    number_source = number_source.replace("let total = 0;", "let total = 1;")
    boolean = loop(
        "    flag = flip(flag);\n    if flag { total = total + 1; };",
        "fn flip(v: Bool) -> Bool { not v };\nlet flag = false;",
    )
    nullable = loop(
        "    let value? = choose(i);\n    if value is not null { total = total + value; };",
        "fn choose(n: Number) -> Number or Null { if n % 3 == 0 { null } else { n } };",
    )
    text = loop(
        "    let value = select(i);\n    total = total + inspect(value);",
        """fn select(n: Number) -> String { if n % 2 == 0 { "λ😀" } else { "alpha" } };
fn inspect(value: String) -> Number { $std::string::length(value) + $std::string::utf8_size(value) };
""",
    )
    path = loop(
        "    let value = select(i);\n    total = total + inspect(value);",
        """fn select(n: Number) -> Path { if n % 2 == 0 { ./folder/λ😀.txt } else { ./other/name.bin } };
fn inspect(value: Path) -> Number {
    $std::string::length($std::path::filename(value) as String)
        + $std::string::length($std::path::extension(value) as String)
};
""",
    )
    ranges = loop(
        "    let values = rows(i);\n    for value in values { total = total + value; };",
        "fn rows(base: Number) { $std::ranges::materialize([base, base + 1, base + 2]) };",
    )
    objects = loop(
        "    let value = make(i);\n    let alias = value;\n    alias::n = i + 1;\n    total = total + inspect(value);",
        """fn make(n: Number) { object { n: n, flag: n % 2 == 0 } };
fn inspect(value) -> Number { if value::flag { value::n * 2 } else { value::n } };
""",
    )
    functions = loop(
        "    total = total + advance(2);",
        """fn counter(seed: Number) {
    let value = seed;
    fn advance(step: Number) -> Number { value = value + step; value };
    advance
};
let advance = counter(1);
""",
    )
    types = loop(
        "    let value = select(i % 2 == 0);\n    if accepts(value) { total = total + 1; };",
        "fn select(flag: Bool) -> Type { if flag { Number } else { String } };\nfn accepts(value: Type) -> Bool { value is Number };\n",
    )
    connections = loop(
        "    let value = select(i % 2 == 0);\n    total = total + $std::string::length(project(value));",
        """fn select(flag: Bool) -> Connection { if flag { ssh://jit-types.invalid } else { $wsl } };
fn project(value: Connection) -> String { (value @ "folder/file.txt") as String };
""",
    )
    processes = loop(
        "    total = total + status(child);",
        """fn status(child: Process) -> Number { child::exit_code };
let child = release /bin/sh("-c", "exit 7");
let ready = child::exit_code;
if ready != 7 { $std::io::println("bad child"); };
""",
    )
    word = 0x12345678
    mask = 0xFFFFFFFF
    for _ in range(size):
        left = (word << 3) & mask
        right = word >> 5
        mixed = ((left & 65535) | (right ^ 2654435769)) ^ mask
        rotated = ((mixed << 7) | (mixed >> 25)) & mask
        rotated = ((rotated >> 11) | (rotated << 21)) & mask
        swapped = int.from_bytes(rotated.to_bytes(4, "little"), "big")
        signed = swapped if swapped < 0x80000000 else swapped - 0x100000000
        zeros = (swapped & -swapped).bit_length() - 1 if swapped else 32
        word = (
            swapped
            + swapped.bit_count()
            + 32
            - swapped.bit_length()
            + zeros
            + ((signed >> 5) & mask) % 97
        ) & mask
    word_source = loop(
        "    total = step(total);",
        """fn step(value: Number) -> Number {
    let b = $std::bits;
    let left = b::shift_left(value, 3);
    let right = b::shift_right(value, 5);
    let mixed = b::bit_or(b::bit_and(left, 65535), b::bit_xor(right, 2654435769));
    let inverted = b::bit_not(mixed);
    let rotated = b::rotate_right(b::rotate_left(inverted, 7), 11);
    let swapped = b::reverse_bytes(rotated);
    (swapped + b::pop_count(swapped) + b::leading_zero_count(swapped)
        + b::trailing_zero_count(swapped) + b::shift_right_signed(swapped, 5) % 97) % 4294967296
};
""",
    )
    word_source = word_source.replace("let total = 0;", "let total = 305419896;")
    parsed = loop(
        "    total = total + parse(i);",
        """fn parse(value: Number) -> Number {
    let text = if value % 2 == 0 { "17" } else { "-23" };
    let flag = if value % 3 == 0 { "true" } else { "false" };
    let number = text as Number;
    let accepted = flag as Bool;
    if accepted { $std::math::copysign(number, -1) } else { $std::math::abs(number) }
};
""",
    )
    even = (size + 1) // 2
    odd = size // 2
    values: tuple[tuple[str, str, int, str], ...] = (
        ("number", number_source, number, "all"),
        ("bool", boolean, even, "all"),
        ("null", nullable, sum(i for i in range(size) if i % 3), "all"),
        ("string", text, even * (len("λ😀") + len("λ😀".encode())) + odd * 10, "all"),
        (
            "path",
            path,
            even * (len("λ😀.txt") + len(".txt"))
            + odd * (len("name.bin") + len(".bin")),
            "all",
        ),
        ("range", ranges, sum(3 * i + 3 for i in range(size)), "all"),
        (
            "object",
            objects,
            sum((i + 1) * (2 if i % 2 == 0 else 1) for i in range(size)),
            "all",
        ),
        ("function", functions, size * (size + 2), "all"),
        ("type", types, even, "all"),
        ("connection", connections, size * len("folder/file.txt"), "all"),
        ("process", processes, size * 7, "posix"),
        ("word32", word_source, word, "all"),
        (
            "scalar-parse",
            parsed,
            sum(
                (-1 if i % 3 == 0 else 1) * (17 if i % 2 == 0 else 23)
                for i in range(size)
            ),
            "all",
        ),
    )
    return tuple(
        TypeFixture(name, source, f"{expected}\n", size, platform)
        for name, source, expected, platform in values
    )
