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

- The unit and integration suite passed. It covers template parsing and expansion, encrypted storage, signing, tamper detection, concurrent jobs, cache reuse, source mapping, and recovery after restart.
- Two fuzzing runs of 200,000 iterations each completed with no unexpected exceptions.
- Documents were compiled and signed in English and the other 23 official EU languages. Extracted PDF text matched the supplied values, and signature verification succeeded.
- A batch of concurrent documents completed successfully.
- A job submitted before process shutdown was recovered after restart, including a job whose signer was registered again after the restart.
- A field value containing `\input{secret}` and `\radix{title}` was compiled as literal text.
- Markers inside comments, `\verb`, and `verbatim` were ignored by the parser.
- Parsed templates were reused from the in-memory cache and from durable storage after the processor was reopened.
- PKCS#12 payloads retained the certificate chain, and detached signatures were accepted or rejected according to the configured trust anchors.

## Limitations

- TeX Live does not ship Maltese hyphenation patterns. Maltese text is supported, and Radix does not require a pattern file for that language.
- PAdES profiles above B-B require the caller to supply a timestamp client, and B-LT or B-LTA also require a revocation source. Those clients are not stored and must be supplied again after a restart.
- Windows and macOS are covered by CI configuration. This validation run was performed on Linux.
- A detached signature covers the compiled PDF bytes. Verification of that signature must use those same bytes.
