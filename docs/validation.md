# Validation

Validation was run on Linux with .NET 10.0.405 and TeX Live.

## Commands

```bash
dotnet build Radix.sln
dotnet test Radix.sln
dotnet run --project tests/Radix.Fuzzing -- 200000 20261228
dotnet run --project tests/Radix.Fuzzing -- 200000 99
```

## Results

- The unit and integration suite passed, including template expansion, encrypted storage, signing, tamper detection, concurrent jobs, and recovery of a completed job after restart.
- Two fuzzing runs of 200,000 iterations each completed with no unexpected exceptions.
- Documents were compiled and signed in English and the other 23 official EU languages. Extracted PDF text matched the supplied values, and signature verification succeeded.
- A batch of six concurrent documents completed successfully.
- A job submitted before process shutdown was recovered after restart, including a job whose signer was registered again after the restart.
- A field value containing `\input{secret}` and `\radix{title}` was compiled as literal text.
- Markers inside comments, `\verb`, and `verbatim` were ignored by the parser.
- Parsed templates were reused from the in-memory cache and from durable storage after the processor was reopened.
- PKCS#12 payloads retained the certificate chain, and detached signatures were accepted or rejected according to the configured trust anchors.

## Defects found and fixed

- Repeat aliases were treated as required top-level fields.
- Startup cleanup deleted compilation directories that belonged to another processor.
- Concurrent reads and writes shared one `AesGcm` instance, which caused integrity failures.
- Concurrent storage transactions conflicted and could leave callers waiting indefinitely.
- Babel rejected Maltese as a package option. Language setup now uses `\babelprovide`.
- Parsed-template cache writes blocked the caller. Cache reads and writes now complete asynchronously.
- Compilation diagnostics always reported column 1. Mapped locations now include the template column.
- Language setup used the first textual `\begin{document}`, including occurrences in comments.

## Limitations

- TeX Live does not ship Maltese hyphenation patterns. Maltese text is supported, and Radix does not require a pattern file for that language.
- PAdES profiles above B-B require the caller to supply a timestamp client, and B-LT or B-LTA also require a revocation source. Those clients are not stored and must be supplied again after a restart.
- Windows and macOS are covered by CI configuration. This validation run was performed on Linux.
- Compilation diagnostics are mapped back to template lines and columns. Repeated fills reuse cached PDFs when the compilation inputs are unchanged. Jobs waiting for signing material return `AwaitingSigner` and resume after the named credentials are registered.
- Unused configuration settings were removed. The test suite now covers public missing-value failures, optional fields, invalid configuration, archive and encoding limits, acknowledgment, and property checks for escaping and delimiter scanning.
- Two broadened fuzzing runs of 200,000 iterations each completed with no unexpected exceptions. Each run also compiled a field value containing TeX special characters and confirmed that the PDF text remained literal.
