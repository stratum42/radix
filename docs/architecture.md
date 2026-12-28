# Architecture

Radix is a stateful processor. A `RadixProcessor` is opened with one `RadixConfiguration` object and owns durable storage and a fixed set of pipeline workers.

## Pipeline

1. A submitted job stores the template and values, then writes the job record to ZoneTree before the caller receives its identifier.
2. Parse workers extract the template schema.
3. Fill workers validate values, escape them, inject Babel language setup, and store a map from each generated line to the original template line and column. `FillAsync` uses this same fill path.
4. Compile workers run XeLaTeX or LuaLaTeX in a private temporary directory. Compilation errors are mapped back to the template through that source map. Repeated fills reuse a cached PDF when the filled source, assets, engine, TeX directory, and languages are unchanged, and they restore auxiliary files from the previous compilation of the same template.
5. Sign workers apply a PAdES signature and store the result.
6. The signed PDF remains stored until the caller acknowledges the job.

Each stage uses an explicitly configured number of dedicated threads and a bounded queue. Each worker runs one stage at a time. Compilation concurrency is limited separately from the worker count. Parse results are reused across fill, and concurrent cache misses for the same template share one parse.

## Storage

Job records, templates, values, filled source, PDFs, and cache entries are stored as encrypted, checksummed records. Large artifacts are split into chunks. Reads decrypt records concurrently. Writes stay serialized so ZoneTree commits remain ordered. The write-ahead log is synchronized before a submission is acknowledged.

Private signing keys, signing callbacks, timestamp clients, and revocation sources are not stored. A recovered job whose signing material is unavailable waits in `AwaitingSigner` until the caller registers the named signer, timestamp client, and revocation source again. `WaitAsync` returns `AwaitingSigner` instead of waiting indefinitely.

A detached signature covers the compiled PDF bytes that were signed. The embedded PAdES signature covers the signed document.

## Failure handling

Parse errors, missing values, and compilation errors fail the job immediately. Transient storage and process failures are retried a bounded number of times. Temporary compilation directories are deleted after each attempt and again when the processor starts.

## Source layout

- `src/Radix.Runtime` contains UTF-8 scanning, limits, worker scheduling, and durable storage.
- `src/Radix.Templates` contains the FParsec template grammar, expansion, language metadata, and the parsed-template codec.
- `src/Radix` contains the public processor, compilation, and signing.
- `RadixProcessor` is split by responsibility: public operations, pipeline stages, cache reuse, signing registration, and job storage.

## Security boundaries

Templates are trusted layout. Field values are untrusted text. Shell escape is disabled, and TeX file access is restricted to the compilation directory. Archive entries are rejected when they escape the working directory or exceed expansion limits.
