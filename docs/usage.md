# Usage

`RadixProcessor` is the library entry point. Open it with one `RadixConfiguration`, then inspect, fill, submit, or produce documents.

## Fill and produce

`InspectAsync` returns the placeholder schema. `FillAsync` validates the supplied values, expands the template, injects Babel language setup, and returns the compilation source. `ProduceAsync` fills, compiles, signs, and returns the signed PDF.

`SubmitAsync` stores a job and returns its identifier. `WaitAsync` returns the signed result, a failure, or `AwaitingSigner`. `ProduceBatchAsync` produces documents in submission order and uses `QueueCapacity` as the in-flight window.

## Jobs

`GetJob` and `ListJobs` report stored jobs. `AcknowledgeAsync` deletes a completed or failed job and its stored artifacts. Call it after the signed PDF has been stored by the caller.

## Signing

Pass a certificate, PKCS#12 payload, or signer callback for the current process. Set `SignerName` only when a named signer has been registered with `RegisterSigner`. A named signer does not fall back to an inline certificate.

Signing material stays in memory. After a restart, register the named signer, timestamp client, and revocation source again. `WaitAsync` returns `AwaitingSigner` until that material is present. Call `WaitAsync` again after registration.

A detached signature covers the compiled PDF bytes. Pass those same bytes and the detached signature to `Verify`.

## Values and templates

`RadixTemplate.FromText`, `FromUtf8`, `FromStreamAsync`, and `FromZip` create templates. `ValueAdapters.FromJson` and `FromDataRecord` convert external data into field values.

Invalid configuration, archives, and encodings throw `RadixFailureException`. Processor operations return `RadixResult<T>`.

## Configuration

`RadixConfiguration` holds the data directory, optional 32-byte storage key, limits, worker counts, compilation defaults, and verification defaults. When the storage key is omitted, Radix creates `storage.key` in the data directory. A supplied key is not written to disk.
