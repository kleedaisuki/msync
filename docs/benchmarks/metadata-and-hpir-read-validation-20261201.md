# Metadata pipe and HPIR read compatibility

Independent functional acceptance for the CLI metadata-pipe entry and bounded
HPIR integer-table/source-name decoder changes. Root-owned attribution and
paired timings are separate; no latency conclusions are drawn from these
checks.

## Exact images and commands

Reference: Native AOT R7
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`,
`artifacts/benchmarks/cache-continuation/candidate-final/msync`.
Accepted follow-up:
`93b6aca0a705ee7dacdc1d0b60eb8326e04b5bbb90a58df90d19d1cf8a648ac4`,
`artifacts/benchmarks/latency-continuation/candidate-followup/msync`.
The integrated checks ran on CPU 12 after CPU 10 was assigned to SSH work.

```sh
taskset -c 12 python3 tests/Msync.EndToEnd/metadata_pipe_journey.py \
  --baseline artifacts/benchmarks/cache-continuation/candidate-final/msync \
  --candidate artifacts/benchmarks/latency-continuation/candidate-followup/msync \
  --work .temp/metadata-followup-all-modes

taskset -c 12 python3 tests/Msync.EndToEnd/hpir_decode_journey.py \
  --baseline artifacts/benchmarks/cache-continuation/candidate-final/msync \
  --candidate artifacts/benchmarks/latency-continuation/candidate-followup/msync \
  --work .temp/hpir-decoder-followup-properties
```

Both receipts have status `complete`. Focused Ruff/mypy checks pass. These are
ordinary real CLI processes, with no product modifications in the validator.

## Metadata semantics

Sixty matched baseline/candidate observations preserve exact exit status,
stdout and stderr, including:

- Exact `--version` and `-V`; option ordering, existing unknown-option/version
  behavior, help precedence, language-server precedence, and non-matching
  `--Version`/`--version=1` spellings.
- Pipe, regular file, real PTY, a broken pipe with no readers, closed fd 1,
  and `/dev/full`. Regular-file mode remains unchanged. PTY output retains its
  normal terminal CRLF translation rather than being treated as pipe output.
- The output/failure cases under auto/off/force/llvm, with an intentionally
  absent LLVM library override: metadata does not initialize guest compilation.
- `--trace PATH --version` preserves the old early return and does not create
  a recording file.

The established broken-pipe result is zero exit status and no stderr; it must
not be changed into SIGPIPE termination or a new diagnostic. Closed stdout
returns 1 with the original access-denied / Bad-file-descriptor cause chain.
`/dev/full` returns 1 with the original No-space-left-on-device message.
The early no-fstat prototype separately passed the initial thirty matched
observations in `.temp/metadata-prototype-compat/`; that does not establish
which descriptor classes used its shortcut. The accepted product's pipe-only
mechanism is identified by its implementation/causal attribution, not inferred
from equal version bytes on a regular file.

## Frozen HPIR and decoder properties

The reference compiler produces one frozen format-8 relocatable image per
source-name shape. Both runtimes consume exactly those bytes; the candidate
never recompiles the fixture to manufacture matching results. The source
captures a mutable closure, materializes two aliased numeric object rows, and
prints the independently derived value 22 (running totals 8 and 14).

An independent typed Python wire walker checks complete format extent and
locates serialized integer tables, source names and a real safepoint root.
All candidate decode work counters equal independently counted wire facts:
24 nonempty integer tables, 36 signed integer values, and 24 bulk tables on
this little-endian host. The short Unicode source identity has 32 reuses and
one materialization. A legal deeply nested source path exceeding 256 UTF-16
units has zero reuses and 33 materializations. UTF-16 code-unit totals are
computed from the actual wire strings, not Python scalar counts.

Disassembly JSON is byte-identical across baseline/candidate, and invalid
runtime Number input retains the exact original `E0300` source name/range
`252..266`. The decoder's source-string reuse changes allocation identity,
not user-visible source attribution.

Three distinct malformed images are rejected without guest output:

1. Truncation inside an actual serialized root integer array, not arbitrary
   artifact-tail removal.
2. A root offset changed to -1 while leaving the table and file extents intact.
3. An oversized signed root-table count.

Each preserves its concrete cause, artifact identity, failed owning decode and
artifact-read spans, failed command and complete exporter session. The initial
integrated image retained an uncoded semantic-root error; the strict harness
reported failure rather than relabeling it as passed. The follow-up fixes this:
`E0401`, `Invalid HPIR base root in 'make' offset -1 (extent 64)`, with the
original source range `50..112`. Truncation/count failures retain their
specific remaining-data cause. A valid sibling command succeeds after the
failures, and the original frozen bytes remain unchanged.

No snapshot-layer telemetry is required: the accepted implementation uses the
original bounded stream. The harness asserts actual integer/source decode
work and the public result/error contract, not an abandoned intermediate
snapshot design.

## Packaged follow-up acceptance

The exact accepted `93b6aca0a705` binary was restaged with the existing pinned
LLVM sidecar through `packaging/build.py`, without rebuilding dependencies or
changing packaging code. Two archive writes from the same staged payload and
fixed epoch are byte-identical: 46,471,115 bytes, SHA-256
`f7f266989be91c68f61ba5bdd2d2bc8f84cd98035ce38e6639e9a61cfe4efde1`.
The payload audit verifies 500 manifest entries, the exact executable hash,
and LLVM 22.1.8 sidecar identity. `packaging/smoke.py` passes actual source,
dry-run, source-absent `.mso`/`.mexe`, standard-library, exact-output and SQLite
telemetry journeys. Explicit LLVM execution compiles and stores objects, then
loads them in a fresh source-free process using the packaged adjacent library.

Receipt:
`artifacts/benchmarks/latency-continuation/followup-package-acceptance.json`.
Archives are under `dist/latency-followup-repro/{a,b}/`; the disposable typed
driver and log are under `.temp/latency-continuation/`. This establishes
same-payload archive reproducibility and local packaged behavior, not
independent Native AOT build determinism or an older-glibc deployment floor.

## Format-8 instruction emission, 2026-12-07

Writing the physical instruction table now mirrors the existing bounded
block reader. Each block contains at most 195 little-endian, 21-byte rows;
the wire format and hashed execution identity bytes stay identical. On
the frozen 13,926-instruction B+ object, encoding the complete object to an
already allocated stream is 2.40× faster in the managed component experiment.
The Native AOT CLI binding comparison is 1.06× paired wall / 1.01× CPU and
uses integrated images; it is not a 2.40× application claim.
[Component and end-to-end controls, fixtures and raw samples](../../artifacts/benchmarks/whole-product-20261207/wire-encoder/README.md).
