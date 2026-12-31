# Changes

## 0.1.0-preview.1

First preview targeting .NET 10 and .NET 11.

- Read complete MT940 statements, including checked intermediate pages.
- Read a common booked subset of ISO 20022 camt.053 and retain transaction details separately from postings.
- Map signed or split CSV amount columns and group by account and currency.
- Reconcile exact amounts, report source positions and reject invalid imports without partial results.
- Project byte-limited JSON pages and validate category suggestions against page-specific entry IDs and application-defined keys.

See [supported formats](docs/formats.md) and [verification notes](docs/roadmap.md).
