# Supported bank formats

The parser reads a constrained subset. The selected reader is explicit. No heuristic can silently substitute a different format, decimal convention, account or encoding.

## Shared rules

- An import is atomic. If the last page fails, earlier statements from the same call are unavailable.
- Amounts have at most 18 digits in all and at most five fractional digits, counting written zeros. MT940 adds a shorter field limit. Exponents, parentheses and implicit scaling are unsupported. Arithmetic uses decimal throughout. The hard limit on entry count keeps sums inside exact decimal capacity even at scale five.
- Each statement has one uppercase three-letter currency. The reader checks syntax and agreement, without validating registry membership or minor-unit policy.
- Booking dates use the calendar of the bank export. An offset such as +02:00 never changes the reported day. A missing booking date can fall back to the value date. Check `IsBookingDateInferred`.
- `Statement.Id` and `Entry.Id` are one-based local anchors such as `s1` and `s1:e4`. They are stable for the same input and options. Distinct uploads can reuse the same anchors. Persist an import identity separately.
- Source lines and character columns start at one. CSV record numbers exclude the header and blank lines. MT940 and XML record numbers count postings across the whole file.
- The library checks no bank signature, IBAN checksum, duplicate-upload key, missing date range or accounting rule. Your application must choose the correct mapping and verify provenance.

### Encodings and streams

UTF-8 is strict. An optional UTF-8 BOM counts toward the byte limit. XML must be UTF-8. MT940 and CSV also support explicit `StatementEncoding.Windows1250`, `StatementEncoding.Latin2` and `StatementEncoding.Dos852` via the platform's code page provider. The process-wide encoding registry stays unchanged. NUL characters are refused.

A stream is read from its current position with no seek. The byte limit uses at most one extra read byte to detect overflow. Byte and character scratch buffers are cleared on return. Each private pool retains at most one array per size class up to 4,194,304 elements. Larger temporary arrays are released after the call. A decoded text copy is needed for parsing, and published fields live as ordinary managed strings. These are sensitive objects. Do not retain them longer than necessary.

| ReadOptions property | Default | Maximum |
| --- | ---: | ---: |
| MaxBytes | 16 MiB | 128 MiB |
| MaxEntries | 50,000 | 500,000 |
| MaxStatements | 512 | 10,000 |
| MaxPages | 2,048 | 50,000 |
| MaxFieldChars | 4,096 | 1,048,576 |
| MaxColumns | 128 | 4,096 |
| MaxDetails | 100,000 | 1,000,000 |
| MaxXmlDepth | 48 | 128 |

All limits are positive. `MaxFieldChars` counts UTF-16 code units in a CSV cell, a complete MT940 tag including continuations or an extracted XML scalar. Remittance lines within a camt.053 detail share an additional combined text limit. Unused XML extensions still count toward input size and nesting. Set limits appropriate to the expected export and the concurrency of your service.

## MT940

The reader accepts plain tag streams, common SOH/ETX block markers and an MT940 FIN text block beginning with `{4:` and ending in `-}`. A FIN closing line can include a balanced trailer block 5, optionally followed by a service block S, and an optional final ETX. Additional material after these blocks is refused. It accepts CRLF, LF and CR. Envelope handling only extracts the text block. Authentication, checksums and signatures remain the transport's responsibility.

| Tags | Behavior |
| --- | --- |
| 20, 21, 25 | Require a statement reference and account. A related reference may appear before the account. The first page's reference is exposed at statement level and all page references are preserved. |
| 28C or 28 | Statement number with up to five digits and an optional positive page number. |
| 60F, 60M | Opening booked amount, currency and date. |
| 61 | Value date, optional entry date, effective sign, optional funds code, amount, transaction code, references and supplementary text. |
| 86 | Full normalized text in `InformationToAccountOwner` on a posting. Information before postings or after closing belongs to the statement. |
| 62M, 62F | Intermediate and final booked closing balances. Each page must reconcile. |
| 64, 65 | Available balances are checked for a valid format and consistent currency. Field 64 is preserved with the page. Field 65 is excluded from the result. Neither affects booked totals. |

Each item of `Statement.Mt940Pages` preserves source position, fields 20 and 21, the optional sequence number, booked balances, any field 64 and a zero-based entry offset with a count. An empty intermediate page has a zero count. The AI projection excludes page metadata.

A multi-page statement starts at page 1. The next 60M must match the preceding 62M in amount, date and currency. Account and statement number must match and the page number must increase by one. Orphan pages and missing final pages fail. `RequireContinuity` additionally checks separate statements for the same account and currency in file order.

C credits and D debits apply directly. RC is a debit reversing a credit, RD is a credit reversing a debit. The optional funds code must match the third character of the currency. A numeric amount occupies at most 15 characters. The decimal comma is mandatory by default, including for whole amounts such as `12,`. This follows the 15d syntax in the [Handelsbanken implementation guide](https://www.handelsbanken.com/tron/xgpu/info/contents/v1/document/72-111414#page=6) and [SWIFT Category 9 reference](https://www.epbf.be/sites/default/themes/custom/zen_epbf/images/pdf_doc/format_description_MT940-MT942.pdf). For a known legacy exporter that omits the comma, opt into `ReadOptions.AllowMt940WholeAmounts`. In that mode `1200` means 1,200 whole currency units. There is no minor-unit conversion. Zero never carries a negative decimal sign bit. The posting direction and reversal flag are preserved independently.

A four-character N, S or F transaction code follows the amount. Two slashes separate bank and customer references. Surrounding padding on those references is removed. Field 61 requires a nonempty first line and permits a single supplementary line.

The default 100-year date window runs from 1950 through 2049. Set `TwoDigitYearMax` to move it. The MMDD booking date lacks a year. For historical imports Wyciag requires exactly one valid calendar date with this month and day in the inclusive interval between the initial 60F and final 62F. Intermediate page balances do not set that interval. Both an impossible date and an ambiguous year cause refusal at the posting line. For example, a July 2024 value date and booking day 0102 in a January 2025 statement yield 2 January 2025. When MMDD is absent, the full value date is retained with `IsBookingDateInferred` set, even if back-valued.

Structured field 86 accepts an optional three- or four-digit code and a repeated tilde, question-mark, less-than or greater-than marker. The [Santander export guide](https://www.santander.pl/regulation_file_server/time20251103092217/download?id=150327&lang=pl_PL#page=180) describes fixed-width physical lines that can split a subfield. The derived structured view joins such wraps, even inside a marker or account number. The source view preserves the text with normalized line endings. Fields 20–27 form the description, 32–33 the other party name and 38, 29 or 31 the account in priority order. Banks assign different meanings to subfields. Treat projections as hints and consult the retained field when onboarding an export. A recognized structured field without a payment title has no projected description. Unstructured text remains available as a whole. Multiple distinct field 86 tags for one posting are refused.

References include [mBank CompanyNet MT940 v1.6](https://www.mbank.pl/pdf/msp-korporacje/bankowosc-elektroniczna/mbank-korpo-opis-formatu-pliku-wyciagow-dziennych-mt940.pdf), [Danske Bank structured MT940](https://danskeci.com/-/media/pdf/danskeci-com/swift-mt/reconciliation/mt940_structured.pdf?hash=D3B541300B39A3FF5862E7BDB096E2A4&rev=87524dc1cab845cc980e5258b8c80dcf) and [ING's structured fields](https://www.ing.pl/_fileserver/item/1002602). These describe bank variants. Compatibility with every export from a particular bank is outside this preview.

## ISO 20022 camt.053

Supply a single XML Document with the namespace `urn:iso:std:iso:20022:tech:xsd:camt.053.001.XX`. The reader recognizes 02 through 13 and extracts a common subset. Synthetic 02, 03, 04 and 08 files also pass the corresponding XSDs. Other versions have no blanket schema-conformance claim. The parser does not perform general XSD validation. It refuses DTDs, different element namespaces, incorrect nesting of key statement elements, unknown direct statement children and multipart pagination.

- Each `BkToCstmrStmt/Stmt` becomes a separate statement. Required fields include the statement ID and an account IBAN or Othr/Id. Acct/Ccy can be inferred from the booked balances. Legal sequence number takes precedence over electronic sequence number.
- Use OPBD for opening and CLBD for closing. PRCD can supply the opening amount if OPBD is absent. If both are present their amounts must agree. Available balances do not replace closing booked balances. INTM and partial pages are refused.
- Only a booked entry is accepted. The status is `Sts` text on older messages and `Sts/Cd` from version 08. PDNG and INFO cause a refusal. Each `Ntry` must have a magnitude in the statement currency and a credit/debit indicator. `RvslInd` is metadata. The credit/debit indicator already gives the direction.
- The report can contain a posting count, amount sum and net amount in `TtlNtries`, and credit/debit counts or sums. If present they must agree with the posted entries.
- A batch with two TxDtls elements still posts once. The reader retains the detail list, including debtor and creditor names and accounts, instruction and transaction IDs, UETR, end-to-end references, remittance lines, document numbers and creditor references where supplied.
- A directly reported detail amount takes precedence over AmtDtls/TxAmt/Amt. The detail amount is unsigned and may be in a different currency. It is not checked against the posting amount. Currency conversion, charges and a bank's allocation conventions belong to the application.
- For a single detail, unstructured remittance lines take precedence over additional text for the display description. Structured references stay in the detail fields. For a batch, the entry-level information is used and no single counterparty is assumed.

References include the [ISO 20022 message archive](https://www.iso20022.org/catalogue-messages/iso-20022-messages-archive?search=camt.053), [v02 message definition report](https://www.iso20022.org/message/mdr/12666/download/111), [CGI-MP bank reporting guidance](https://www.swift.com/swift-resource/252088/download) and [mBank CompanyNet camt.053.001.08](https://www.mbank.pl/pdf/msp-korporacje/bankowosc-elektroniczna/opis-formatu-pliku-eksportu-wyciagow-dziennych-camt.053.001.08.pdf).

## CSV

A profile maps columns by trimmed, ordinal case-insensitive header names. The reader rejects missing fields, duplicate names, duplicate mappings and rows of varying width. Extra columns are ignored after size checks unless `RejectUnmappedColumns` is enabled. This flag protects a fixed export layout against a newly introduced column that changes the interpretation of an amount. Every row must belong to the declared export. Exclude bank preambles and footers beforehand.

CSV uses [RFC 4180](https://www.rfc-editor.org/rfc/rfc4180) quoting, with CRLF, LF or CR accepted between records. Inside quoted text the original line breaks are retained. Empty physical lines outside records are ignored. A separator is a comma, semicolon, tab or vertical bar. Double quotes inside a quoted field must be doubled.

| Mapping | Input convention |
| --- | --- |
| BookingDate, ValueDate | Exact yyyy-MM-dd, yyyyMMdd, dd.MM.yyyy, dd/MM/yyyy, MM/dd/yyyy, yyyy-MM-dd HH:mm:ss, yyyy-MM-ddTHH:mm:ss or dd.MM.yyyy HH:mm:ss. Time is validated, then discarded. |
| Signed amount | Optional leading plus or minus. Positive values credit the account. |
| Split amount | Separate unsigned credit and debit columns. Use blank or zero for the inactive side. Two nonzero values, two zeros and two blanks are ambiguous and fail. |
| DecimalSeparator | A dot or comma. Quote cells whose decimal separator also separates columns. |
| GroupSeparator | Omitted by default. A space, nonbreaking space, narrow nonbreaking space, dot, comma or apostrophe may be declared explicitly. Grouping must follow groups of three. |
| Account, Currency | Fixed metadata or mapped columns. Each distinct account and currency pair creates a separate group. Account identifiers match exactly after trimming mapped values. |
| Status | Optional `new CsvStatus("State", "BOOKED", "COMPLETED")`. Supply 1–16 distinct accepted values of up to 64 characters. Comparison is ordinal and case-insensitive after trimming the cell. Anything else rejects the file, with the position of the offending cell. |
| BalanceAfter | Balance after each posting. A gap or inconsistent row fails the import. |
| Order | Oldest first, or newest first including the order of same-day postings. Dates within each group must agree with the selected order. |

A profile describes the amount already posted to the account. The reader does not infer a provider-specific FX leg, charge, settlement status or pending operation. An unmapped status column has no effect on row inclusion. If the file contains pending rows, map the status or filter them in a separate application step that keeps a source audit. A first-row fee cannot be detected from subsequent running balances alone when the opening balance is inferred.
