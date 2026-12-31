# Contributing to Wyciag

Wyciag reads bank statements. Keep the public API usable from both .NET 10 and .NET 11. Build with the .NET 11 SDK.

1. Work from the references in docs/formats.md. Only synthetic account activity belongs in this repository. Do not copy documents, production extracts or third-party implementations.
2. Keep src/Wyciag pure C# with no package references, native code, unsafe code, process-global encoding registration or runtime reflection.
3. Reject a malformed import as a whole. Preserve the format, location and reason. Never put customer values in diagnostics. Bound all work, respect cancellation and leave caller streams open.
4. Every booked entry counts once. Keep its currency, sign and exact decimal value. Never silently round an input or merge distinct accounts. Exercise both signs, reversals, duplicate/missing fields, year boundaries and balance checks.
5. The AI API is local and side-effect free. It exposes a bounded view of a single statement. Validate suggestions against the original page. Never let a model specify monetary facts, identifiers outside that page or actions.
6. Test both targets in Release with `dotnet run --project tests/Wyciag.Tests -c Release -f net11.0` and the same command with net10.0. See docs/roadmap.md for the schema, benchmark and NativeAOT checks.

Keep source, tests and reproducible evidence together. Do not add a hosted CI workflow.
