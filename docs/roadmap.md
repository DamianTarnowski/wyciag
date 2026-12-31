# Verification and roadmap

## Preview 0.1.0

The first target is a predictable import boundary. Keep each posting linked to the source file, check balances without floating-point operations and give AI-assisted applications a small, explicit projection. The library produces data and validated proposals. The application owns any business action.

### Compatibility checks

On 31 December 2026 the Release builds used SDK 11.0.101 on Ubuntu x64 with .NET 10.0.16 and .NET 11.0.1.

- 274 tests passed on each framework with no skips. The suite checks all three formats, both MT940 reversal marks, split statements, grouped currencies, exact totals and line positions. Independent integer-ledger cases render the same bookings into all three grammars. A deterministic mutation run checks refusals and invariants on damaged data.
- The synthetic camt.053 samples were checked against external XML schemas for versions 02, 03, 04 and 08. This extra check covers the fixtures. It does not assert that every accepted export passes a full XSD validation.
- A separate C# 14 consumer reads a local NuGet package on both target frameworks. The check compares the actual loaded binaries with the packaged binaries and refuses any runtime dependency in the manifest. The same consumer runs as a NativeAOT Linux x64 executable on .NET 11. In a Release build from a source copy without Git metadata, both portable PDBs’ document paths and both DLL CodeView paths began with `/_/`.
- Context budgets, Unicode boundaries, category keys, duplicate suggestions, unauthorized fields and stale IDs have deterministic tests. These are local contract checks and say nothing about the quality of a model's choices.

```sh
dotnet build Wyciag.slnx -c Release
dotnet run --project tests/Wyciag.Tests -c Release -f net10.0 --no-build
dotnet run --project tests/Wyciag.Tests -c Release -f net11.0 --no-build
WYCIAG_FUZZ=120 dotnet run --project tests/Wyciag.Tests -c Release -f net11.0 --no-build
bash eng/verify-package.sh --aot
```

The optional mutation duration is in seconds, up to 600. Every ordinary run already executes 256 mutation rounds. A separate 120-second mutation run on .NET 11 passed. The package check uses Bash and unzip. Omit `--aot` when the [NativeAOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) are unavailable.

### Independent schema validation

Put unmodified `02.xsd`, `03.xsd`, `04.xsd` and `08.xsd` files outside the repository. The corresponding camt.053 message definitions are in the [ISO 20022 message archive](https://www.iso20022.org/catalogue-messages/iso-20022-messages-archive?search=camt.053). The preview run used the public mirrors linked below. No XSD file is redistributed.

| Mirrored schema | SHA-256 of tested bytes |
| --- | --- |
| [02](https://github.com/genkgo/camt/blob/master/assets/camt.053.001.02.xsd) | `05ec472590dda5e433fd646e9cf3849fa1ba01c033052aaca3089cec6862692d` |
| [03](https://github.com/genkgo/camt/blob/master/assets/camt.053.001.03.xsd) | `6e129e3220bade906a4cb52607a7087c96661497c9d07395d42dd77b36cc994a` |
| [04](https://github.com/genkgo/camt/blob/master/assets/camt.053.001.04.xsd) | `48e91ed5adc8a957be7d407495dcf9b3ac9e502e41962e45eba70155c8a32e3d` |
| [08](https://github.com/genkgo/camt/blob/master/assets/camt.053.001.08.xsd) | `c3cfac080dc31476bde7444b05d00e1b23558d5e44529e58d0ad562e6013873d` |

```sh
dotnet run --project eng/Wyciag.SchemaCheck -c Release -f net11.0 -- /path/to/schemas
```

The reference movements were +7.50 USD for 02, 0 JPY for 03, −90 GBP for 04 and −100 EUR for 08. The last sample includes a grouped posting, a credit reversal and an available balance different from the booked closing balance.

## MT940 interoperability checks

The [MT940 tests](../tests/Wyciag.Tests/Mt940Tests.cs) pin several choices that would otherwise change the meaning of a posting. The [format guide](formats.md) links to the bank manuals.

| Case | Expected result |
| --- | --- |
| July 2024 value date, MMDD 0102, January 2025 statement | Booking date 2 January 2025 from the full statement period |
| Leap day missing from the period or the same MMDD present in two years | Refusal at the booking field |
| A wrapped marker or account number in field 86 | Preserve source text with normalized line endings and derive fields from the joined structure |
| Empty first line or a second continuation of field 61 | Refusal at the source line |
| Missing decimal comma | Refusal by default, explicit whole-unit interpretation for a known variant |
| Reversed zero-value debit | Preserve debit direction and reversal separately, normalize the decimal sign bit |
| FIN text closing with ETX, balanced block 5 or a following service block | Recognize the supported envelope boundaries and refuse unconsumed extra material |
| Intermediate page with no entries | Preserve its reference, balances and empty range |
| Page 1 followed by page 3 with matching balances | Refusal at the page number |

The [AI tests](../tests/Wyciag.Tests/AiTests.cs) also check that MT940 page references and intermediate balances stay out of both the generated context and the response schema.

## Measurement method

The host was a shared Xeon E5-2660 v2 server running Linux x64 and .NET 11.0.1. Results below use a fresh Release process per reader and the default runtime settings. Each row is the median of three process medians, with eleven measured imports in each process after warm-up. CPU includes all process threads. Allocation is the cumulative number of managed bytes allocated on the reader's thread during a single call. Reused buffers are not charged a second time. Peak RSS is the highest resident memory of the three processes, including data generation, startup and all repetitions.

The CSV timing order changed under different runtime options. The timing spread matters. Each process runs on a shared machine and runtime compilation continues during the workload. Compare the process medians with the accompanying direct-optimization and larger-input runs before drawing conclusions.

### 10,000 postings under the default runtime

| Reader | First call | Time | CPU | Allocated | Peak RSS | Process medians |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Wyciag MT940 | 273.2 ms | 51.6 ms | 94.6 ms | 3.93 MB | 81.3 MiB | 41.7–63.1 ms |
| Mt940.Net | 580.5 ms | 133.8 ms | 149.3 ms | 44.64 MB | 75.4 MiB | 127.7–151.0 ms |
| Wyciag camt.053 | 833.9 ms | 140.5 ms | 145.2 ms | 12.51 MB | 97.0 MiB | 129.3–149.8 ms |
| Camt.Net | 1046.2 ms | 219.3 ms | 235.6 ms | 36.22 MB | 140.6 MiB | 204.7–249.8 ms |
| Wyciag CSV | 317.0 ms | 40.0 ms | 68.0 ms | 3.22 MB | 65.6 MiB | 34.3–41.3 ms |
| Sylvan CSV adapter | 274.3 ms | 33.9 ms | 52.9 ms | 3.77 MB | 60.1 MiB | 18.2–34.2 ms |
| Wyciag AI projection | 436.4 ms | 56.4 ms | 112.0 ms | 6.56 MB | 59.7 MiB | 54.7–59.2 ms |

[Individual processes](measurements/net11-default/processes.csv) · [Summary](measurements/net11-default/summary.csv)

### Sensitivity to runtime and input size

The first column used one visible processor and disabled tiered compilation for 10,000 postings. The larger run used the default runtime and seven measured repetitions per process. Each data point still represents the median of three process medians.

| Reader | 10,000 rows, direct optimization | 40,000 rows, default runtime | Allocated at 40,000 rows |
| --- | ---: | ---: | ---: |
| Wyciag MT940 | 20.1 ms | 98.9 ms | 15.76 MB |
| Mt940.Net | 146.9 ms | 643.1 ms | 180.32 MB |
| Wyciag camt.053 | 156.3 ms | 649.5 ms | 76.34 MB |
| Camt.Net | 269.6 ms | 1008.2 ms | 145.05 MB |
| Wyciag CSV | 15.4 ms | 94.9 ms | 12.89 MB |
| Sylvan CSV adapter | 17.3 ms | 77.7 ms | 15.14 MB |
| Wyciag AI projection | 38.8 ms | 160.0 ms | 26.21 MB |

[Direct optimization processes](measurements/net11-single/processes.csv) · [Direct optimization summary](measurements/net11-single/summary.csv) · [40,000 posting processes](measurements/net11-large/processes.csv) · [40,000 posting summary](measurements/net11-large/summary.csv)

### Engineering choices

A scratch array is cleared after decoding and extracting all fields. A private, size-bounded pool lets subsequent reads reuse the array without retaining references to decoded source characters in returned entries. XML scalar parsing reuses a short character buffer for amounts, dates and debit/credit indicators. The CSV scanner uses delimiter searches and avoids allocating an account or currency string on every row of a single group.

Forcing optimized JIT compilation across the parsers had mixed results on small and large inputs. In particular the first small import cost more on both text formats and warmed XML reads could slow down. The preview keeps the runtime defaults. In the 10,000-entry default run, the CSV adapter completed sooner even though Wyciag allocated fewer managed bytes. The MT940 and CSV processes also reached higher peak RSS than their reference processes. Smaller managed allocation totals therefore do not imply smaller resident memory.

### Repeating the measurements

Build first. The console benchmark takes an entry count between 1 and 40,000 and a repetition count. The Python harness requires Python 3 and GNU time at `/usr/bin/time`. Each output directory must be new.

```sh
dotnet build bench/Wyciag.Bench -c Release -f net11.0
dotnet run --project bench/Wyciag.Bench -c Release -f net11.0 --no-build -- 10000 11
python3 eng/measure.py artifacts/default --entries 10000 --launches 3 --repeats 11
python3 eng/measure.py artifacts/single --entries 10000 --launches 3 --repeats 11 --single
python3 eng/measure.py artifacts/large --entries 40000 --launches 3 --repeats 7
```

The harness starts a fresh process for each reader and reverses the order every other launch. Each process times the first import separately, warms up twice more, then reports its median over the measured calls. Process startup and ledger generation are outside the timed region. The CSV export contains quoted descriptions and a running balance. The MT940 and XML exports carry the same synthetic entries and independent opening and closing balances. Each run checks every amount and date against a deterministic integer series. XML includes a remittance line in one transaction detail per posting.

Reference code uses [Mt940.Net 0.3.0](https://www.nuget.org/packages/Mt940.Net/0.3.0), [Camt.Net 1.2.0](https://www.nuget.org/packages/Camt.Net/1.2.0) and [Sylvan.Data.Csv 1.4.4](https://www.nuget.org/packages/Sylvan.Data.Csv/1.4.4). The CSV adapter maps six fields into a small materialized row and checks its running balance on a single known account. The adapters and Wyciag do not expose identical metadata or perform identical format checks. The results describe a single workflow.

For `ai`, the import happens before timing. Each repetition projects all postings into pages of up to 64 entries and 16 KiB, with descriptions and a three-key schema. There is no model request.

## Next checks

1. Test more independent synthetic templates covering account currencies, multiple bank conventions and genuine page boundaries before broadening compatibility claims.
2. Measure statement sizes typical of interactive applications alongside batch workloads. Prioritize reductions in allocations that do not weaken source diagnostics or data minimization.
3. Evaluate more schema versions independently before naming a bank or variant as a supported integration. Keep proprietary transaction interpretation outside the common posting arithmetic.
