# Validation

Validation was run on Linux with .NET 10 and TeX Live.

## Commands

```bash
dotnet build Radix.sln
dotnet test Radix.sln
dotnet run --project tests/Radix.Fuzzing -- 200000 20261228
dotnet run --project tests/Radix.Fuzzing -- 200000 99
```

The fuzzing executable is separate from `dotnet test`. Its compilation check uses `pdftotext`.

## Results

- The unit and integration suite passed. It covers template parsing and expansion, encrypted storage, signing, tamper detection, concurrent jobs, cache reuse, source mapping, and recovery after restart.
- Two fuzzing runs of 200,000 iterations each completed with no unexpected exceptions.
- A field value containing TeX special characters was compiled as literal text.
- Markers inside comments, `\verb`, and `verbatim` were ignored by the parser.
- Parsed templates were reused from the in-memory cache and from durable storage after the processor was reopened.
- PKCS#12 payloads retained the certificate chain, and detached signatures were accepted or rejected according to the configured trust anchors.
- CI runs the full TeX suite on Linux. Windows and macOS CI jobs build the solution.

## Limitations

- TeX Live does not ship Maltese hyphenation patterns. Maltese text is supported, and Radix does not require a pattern file for that language.
- PAdES profiles above B-B require the caller to supply a timestamp client, and B-LT or B-LTA also require a revocation source. Those clients are not stored and must be supplied again after a restart.
- A detached signature covers the compiled PDF bytes. Verification of that signature must use those same bytes.
