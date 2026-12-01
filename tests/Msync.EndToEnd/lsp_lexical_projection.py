#!/usr/bin/env python3
"""Verify lexical shielding, ranges and reused projections through actual LSP."""

from __future__ import annotations

import argparse
import re
import sqlite3
from pathlib import Path

from lsp_analysis_journey import diagnostics, notify
from lsp_latency import Client

ROOT = Path(__file__).resolve().parents[2]
SOURCE = '# astral 😀 $std\r\nlet name = "a😀\r\nb";\rlet number = 42;\r\n'


def position(text: str, offset: int) -> dict[str, int]:
    lines: list[str] = re.split(r"\r\n|\r|\n", text[:offset])
    return {
        "line": len(lines) - 1,
        "character": len(lines[-1].encode("utf-16-le")) // 2,
    }


def request_params(uri: str, text: str, offset: int) -> dict[str, object]:
    return {"textDocument": {"uri": uri}, "position": position(text, offset)}


def run(binary: Path, workspace: Path, database: Path | None) -> list[object]:
    server_args: list[str] = ["--no-config", "--no-telemetry"]
    if database is not None:
        server_args = [
            "--telemetry-db",
            str(database),
            "--telemetry-level",
            "diagnostics",
        ]
    uri = (workspace / "projection.msync").as_uri()
    checked: list[object] = []
    client = Client(binary, cwd=workspace, server_arguments=server_args)
    try:
        initialized, _ = client.request(
            "initialize",
            {
                "capabilities": {
                    "textDocument": {
                        "completion": {
                            "completionItem": {
                                "resolveSupport": {"properties": ["documentation"]}
                            }
                        }
                    }
                }
            },
        )
        assert initialized["capabilities"]["positionEncoding"] == "utf-16"
        token_names = initialized["capabilities"]["semanticTokensProvider"]["legend"][
            "tokenTypes"
        ]
        notify(client, uri, 1, SOURCE, opening=True)
        assert diagnostics(client, uri, 1)["diagnostics"] == []
        token_params: dict[str, object] = {"textDocument": {"uri": uri}}
        tokens, _ = client.request("textDocument/semanticTokens/full", token_params)
        repeated_tokens, _ = client.request(
            "textDocument/semanticTokens/full", token_params
        )
        assert repeated_tokens == tokens
        line = column = 0
        projected: list[tuple[int, int, int, str]] = []
        for index in range(0, len(tokens["data"]), 5):
            dl, dc, length, kind, _ = tokens["data"][index : index + 5]
            line += dl
            column = dc if dl else column + dc
            projected.append((line, column, length, token_names[kind]))
        assert (
            0,
            0,
            len("# astral 😀 $std".encode("utf-16-le")) // 2,
            "comment",
        ) in projected
        assert (1, 11, 4, "string") in projected and (2, 0, 2, "string") in projected
        checked.append(tokens)

        name_offset = SOURCE.index("name")
        hovered, _ = client.request(
            "textDocument/hover", request_params(uri, SOURCE, name_offset)
        )
        assert "name: String" in hovered["contents"]["value"], hovered
        assert hovered["range"] == {
            "start": position(SOURCE, name_offset),
            "end": position(SOURCE, name_offset + 4),
        }, hovered
        keyword_offset = SOURCE.index("let")
        keyword, _ = client.request(
            "textDocument/hover", request_params(uri, SOURCE, keyword_offset)
        )
        assert keyword["contents"]["kind"] == "markdown" and "Bind a mutable value" in keyword["contents"]["value"]
        assert "range" not in keyword
        absent, _ = client.request(
            "textDocument/hover",
            {"textDocument": {"uri": (workspace / "absent.msync").as_uri()}, "position": {"line": 0, "character": 0}},
        )
        assert absent is None
        checked.extend((hovered, keyword, absent))

        shielded, _ = client.request(
            "textDocument/completion",
            request_params(uri, SOURCE, SOURCE.index("$std") + 4),
        )
        assert shielded == [], shielded
        complete, _ = client.request(
            "textDocument/completion", request_params(uri, SOURCE, len(SOURCE))
        )
        repeated, _ = client.request(
            "textDocument/completion", request_params(uri, SOURCE, len(SOURCE))
        )
        assert repeated == complete
        item = next(candidate for candidate in complete if candidate["label"] == "name")
        insertion = position(SOURCE, len(SOURCE))
        assert item["textEdit"] == {
            "range": {"start": insertion, "end": insertion},
            "newText": "name",
        }
        assert (
            item["data"] == ["msync", 1, len(SOURCE.encode("utf-16-le")) // 2]
            and "documentation" not in item
        )
        resolved, _ = client.request("completionItem/resolve", item)
        assert resolved["documentation"]["kind"] == "markdown"
        # Scope binding enumeration can vary across fresh processes. Within a
        # revision, assert the original response order above before comparing
        # the unchanged alternatives and their fields across binaries.
        checked.extend(
            (sorted(complete, key=lambda candidate: candidate["label"]), resolved)
        )

        for version, unfinished in enumerate(
            ('let pending = "ab$std', "let pending = name is <ab$std"), 2
        ):
            text = SOURCE + unfinished
            notify(client, uri, version, text)
            reported = diagnostics(client, uri, version)["diagnostics"]
            assert len(reported) == 1 and reported[0]["code"] == "E0104", reported
            shielded, _ = client.request(
                "textDocument/completion", request_params(uri, text, len(text))
            )
            assert shielded == [], (text, shielded)
            unfinished_tokens, _ = client.request(
                "textDocument/semanticTokens/full", token_params
            )
            checked.extend((reported, unfinished_tokens))

        text = SOURCE + "let recovered = 7;\r\n"
        notify(client, uri, 4, text)
        assert diagnostics(client, uri, 4)["diagnostics"] == []
        recovered, _ = client.request(
            "textDocument/completion", request_params(uri, text, len(text))
        )
        assert any(item["label"] == "recovered" for item in recovered)
        checked.append(sorted(recovered, key=lambda candidate: candidate["label"]))

        appended = text + "let appended = name;\r\n"
        notify(client, uri, 5, appended)
        assert diagnostics(client, uri, 5)["diagnostics"] == []
        prior_definition, _ = client.request(
            "textDocument/definition",
            request_params(uri, appended, appended.rindex("name")),
        )
        assert prior_definition == {
            "uri": uri,
            "range": {
                "start": position(appended, SOURCE.index("name")),
                "end": position(appended, SOURCE.index("name") + 4),
            },
        }, prior_definition
        append_completion, _ = client.request(
            "textDocument/completion", request_params(uri, appended, len(appended))
        )
        assert {"name", "number", "recovered", "appended"} <= {
            proposal["label"] for proposal in append_completion
        }, append_completion
        checked.extend(
            (
                prior_definition,
                sorted(append_completion, key=lambda proposal: proposal["label"]),
            )
        )
        return checked
    finally:
        client.close()


def inspect(database: Path) -> None:
    with sqlite3.connect(database) as db:
        assert db.execute("SELECT status, exporter_error FROM sessions").fetchall() == [
            ("complete", None)
        ]
        rows = db.execute(
            """SELECT s.name, s.status, parent.name, a.key, a.value
               FROM spans s JOIN spans parent ON parent.span_id = s.parent_span_id
               JOIN attributes a ON a.record_id = s.id
               WHERE s.name IN ('lsp.completion', 'lsp.semantic_tokens')"""
        ).fetchall()
        assert rows and all(
            status == "ok" and parent == "lsp.request"
            for _, status, parent, _, _ in rows
        )
        expected = {
            ("lsp.completion", "lexical.literal_index", "build"),
            ("lsp.completion", "lexical.literal_index", "reuse"),
            ("lsp.completion", "completion.encoding", "typed"),
            ("lsp.semantic_tokens", "lexical.source", "revision"),
            ("lsp.semantic_tokens", "semantic_tokens.projection", "reuse"),
            ("lsp.semantic_tokens", "semantic_tokens.encoding", "build"),
            ("lsp.semantic_tokens", "semantic_tokens.encoding", "reuse"),
        }
        assert expected.issubset(
            {(span, key, value) for span, _, _, key, value in rows}
        ), rows
        token_bytes = db.execute(
            """SELECT m.value_int FROM spans s
               JOIN metrics m ON m.record_id = s.id
               WHERE s.name = 'lsp.semantic_tokens'
                 AND m.key = 'semantic_tokens.encoded_bytes'"""
        ).fetchall()
        assert token_bytes and all(count > 0 for (count,) in token_bytes)
        hover_kinds = db.execute(
            """SELECT s.status, parent.name, a.value FROM spans s
               JOIN spans parent ON parent.span_id = s.parent_span_id
               JOIN attributes a ON a.record_id = s.id
               WHERE s.name = 'lsp.hover' AND a.key = 'hover.kind'"""
        ).fetchall()
        assert {"semantic", "keyword", "none"} <= {
            kind for status, parent, kind in hover_kinds
            if status == "ok" and parent == "lsp.request"
        }, hover_kinds
        resolved = db.execute(
            """SELECT s.status, parent.name, a.value FROM spans s
               JOIN spans parent ON parent.span_id = s.parent_span_id
               JOIN attributes a ON a.record_id = s.id
               WHERE s.name = 'lsp.completion.resolve'
                 AND a.key = 'completion.resolve.outcome'"""
        ).fetchall()
        assert ("ok", "lsp.request", "documented") in resolved, resolved
        resolve_metrics = db.execute(
            """SELECT m.key, m.value_int FROM spans s
               JOIN metrics m ON m.record_id = s.id
               WHERE s.name = 'lsp.completion.resolve' AND s.status = 'ok'"""
        ).fetchall()
        assert {
            "completion.resolve.copy_ns", "completion.resolve.lookup_ns",
            "completion.resolve.render_ns", "completion.source_offset",
            "document.generation", "document.utf16_units", "managed.allocated_bytes",
        } <= {key for key, value in resolve_metrics if value >= 0}, resolve_metrics
        foreign = db.execute(
            """SELECT parent.name, metric.key, metric.value_int
               FROM spans s JOIN spans parent ON parent.span_id = s.parent_span_id
               JOIN metrics metric ON metric.record_id = s.id
               WHERE s.name = 'editor.observation.foreign_declarations'
                 AND s.status = 'ok'
                 AND metric.key IN ('scopes.skipped.single_source', 'declarations.required')"""
        ).fetchall()
        assert {"scopes.skipped.single_source", "declarations.required"} <= {
            key
            for parent, key, count in foreign
            if parent == "editor.observation.freeze" and count > 0
        }, foreign


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--work", required=True, type=Path)
    args = parser.parse_args()
    work = args.work.resolve()
    work.mkdir(parents=True, exist_ok=False)
    database = work / "projection.sqlite"
    actual = run(args.binary.resolve(), work, database)
    if args.baseline is not None:
        assert run(args.baseline.resolve(), work, None) == actual, (
            "lexical/token/completion wire projection changed"
        )
    inspect(database)
    print(
        "PASS: native LSP UTF-16 lexical projection, shielded incomplete literals, revision reuse and recovery"
    )


if __name__ == "__main__":
    main()
