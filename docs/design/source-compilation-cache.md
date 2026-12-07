# File-source compilation reuse

A recurring file-source `run` or `check` need not build the same semantic HIR,
optimize the same module and lower the same relocatable on every fresh CLI
invocation. A private content-keyed store retains **successful relocatable
compilations only**. A run decodes the artifact and performs normal contextual
preparation, runtime I/O and diagnostics. A check verifies the authenticated
entry and reports the same successful full check without decoding unused code.
The request still reads its actual source text, supplying the normal diagnostic
snapshot for runtime errors.

## Inputs and boundaries

The identity is SHA-256 over a versioned domain, the CLI/compiler/HIR/optimizer/
Core assembly MVIDs, optimization level, length-framed source label, full input
path and exact UTF-16 source text. The ordinary source binder currently reads
only the input and the standard module catalog embedded in the compiler assembly;
resource additions and changes alter its deterministic build identity. A future
external source-import mechanism must contribute its inputs before using this
boundary. Source file mtimes, working directory used for binding, runtime input,
environment-based path selection, endpoint state and execution results are not
substitutes for compiler inputs. A moved origin keeps its own diagnostic
identity. Stdin, REPL states, editor analyses, explicit artifact commands and
named compiler stages retain their own paths.

The cache uses the platform user cache root (`$XDG_CACHE_HOME/msync/source-cache`,
its home-directory default, or local application data on Windows). Override it
with a private directory in `MSYNC_SOURCE_CACHE`; `off` selects fresh compilation.
Finding a slot uses only the origin, source length and optimization level. The
fast fingerprint is a selection hint, never a proof of validity. Empty slots
require neither a digest provider nor creation of a cache/key file. A successful
source compilation taking less than 20 ms is not published: its directly
measured work does not justify the cold digest/encoding cost on short commands.
The same input and build can move between direct compilation and reuse as these
relative costs vary without altering language or artifact semantics.
It contains 128 replacement slots with a maximum entry size of 8 MiB each,
plus one local HMAC key. A slot collision costs a miss only. Same-directory
atomic publication requires no lock across compiler processes. Write, read,
authentication or capacity failures leave the original normal compilation/run
and diagnostics available. The file store shares the existing LLVM object
cache's private-file and key ownership implementation; the slot namespace and
key are distinct. It stores relocatable program constants and source locations;
removing the cache simply requires the next launch to compile again.

## Observation and precedent

`compiler.source_cache.lookup`, `.read` and `.store` report source origin,
availability/failure, hit/miss reason, slot, byte counts and whether the hit
supplied a successful check or relocatable code. Actual compilation, encoding,
decoding, preparation and execution keep their existing observations. No
compiler transformation is recorded as having run on a hit.

[ccache direct mode](https://ccache.dev/manual/latest.html#_the_direct_mode)
illustrates why all transitive compiler inputs must be part of a reusable
result. [Build Systems à la Carte](https://www.microsoft.com/en-us/research/publication/build-systems-la-carte/)
distinguishes verifying and reconstructing work: `check` needs evidence of
successful compilation; `run` needs its relocatable result. Neither authorizes
reusing a previous execution.
