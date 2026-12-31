# Handling private data

Bank statements contain confidential data. Use bounded imports. Choose the correct encoding and CSV conventions. Budget for decoded text and the entire result when setting concurrency and memory limits.

Never publish a bank export, prompt, statement object, account ID, real transaction reference or customer identity in a bug report. Reproduce the behavior with a small synthetic example. For a sensitive issue, use the repository's private reporting channel or contact the maintainer privately.

Only send a projection to a model if the application has authority to disclose it. Dates, amounts and totals are confidential even with text omitted. Treat text fields and tool responses as untrusted data. Keep prompts, authorization, write policy and audit in the application. An accepted category is a proposal.

Arithmetic consistency does not verify provenance. The reader does not authenticate the bank, determine whether an upload is a duplicate or verify a transfer.
