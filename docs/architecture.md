# Architecture

Radix is a stateful processor. A `RadixProcessor` owns durable storage and a fixed set of pipeline workers.

## Pipeline

1. A submitted job is written to ZoneTree before the caller receives its identifier.
2. Parse workers extract the template schema.
3. Fill workers validate values, escape them, and inject Babel language setup.
4. Compile workers run XeLaTeX in a private temporary directory.
5. Sign workers apply a PAdES signature and store the result.
6. The signed PDF remains stored until the caller acknowledges the job.

Each stage uses an explicitly configured number of dedicated threads and a bounded queue. Field and batch work is divided into contiguous ranges. Compilation concurrency is limited separately from the worker count.

## Storage

Job records, templates, values, filled source, PDFs, and cache entries are stored as encrypted, checksummed records. Large artifacts are split into chunks. The write-ahead log is synchronized before a submission is acknowledged.

Private signing keys and signing callbacks are not stored. A recovered job whose signer is unavailable waits in `AwaitingSigner` until the caller registers that signer again.

## Failure handling

Parse errors, missing values, and compilation errors fail the job immediately. Transient storage and process failures are retried a bounded number of times. Temporary compilation directories are deleted after each attempt and again when the processor starts.

## Security boundaries

Templates are trusted layout. Field values are untrusted text. Shell escape is disabled, and TeX file access is restricted to the compilation directory. Archive entries are rejected when they escape the working directory or exceed expansion limits.
