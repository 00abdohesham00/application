# PS4 PKG raw-entry fingerprinting

The application can calculate a SHA-256 fingerprint for every entry payload in a structurally valid PS4 PKG without extracting or interpreting its contents.

## What is hashed

- The exact stored byte range declared by each validated PKG entry.
- Encrypted entries are included as raw ciphertext/stored bytes and retain their encrypted flag in the report.
- Empty entries receive the SHA-256 of an empty byte sequence.
- Entry order and metadata are retained in the returned report.

## Safety limits

- Maximum 100,000 entries.
- Maximum 2 GiB aggregate payload bytes read per operation.
- Uses the existing PKG header/entry-table inspector, including its bounds and overlap rejection.
- Holds a read-only source handle while validating and hashing; checks cancellation during each payload.
- Does not write to or modify the source package.

## Important limitations

A matching hash establishes byte-for-byte identity for the hashed stored payload only. It does not prove package authenticity, signature validity, successful decryption, decompression, or compatibility with a PS4 or Xbox 360 runtime. No keys are derived and no encrypted content is decrypted. This is an integrity and comparison primitive for authorized package analysis, not a game-content extractor.


## Comparing two PKG builds

The desktop toolbar also provides **Compare Two PKGs**. Select the baseline package first and the newer package second. The workflow fingerprints both packages with the same bounded raw-entry SHA-256 service, then writes a JSON comparison report.

Entries are matched by numeric PKG entry ID. The report classifies IDs as unchanged, changed, added, removed, or ambiguous. An ID duplicated in either package is marked ambiguous; the comparer does not guess which duplicate corresponds to which. File offsets are ignored because entry placement can change between builds. The report includes before/after entry details and explicit limitations.

This comparison is byte-level only. A changed hash does not explain what changed inside a model, texture, script, or other resource. Encrypted payloads remain ciphertext and are never decrypted. The operation is cancellable and writes the report through a temporary file before publication.

Imported or constructed fingerprint inventories are also checked before comparison: schema and summary counts must agree, source names must be plain file names, content IDs and entry labels are bounded, SHA-256 values must be hexadecimal, byte totals must match the entries, and the limitations list must be present. Invalid inventories are rejected rather than compared.


### Comparison semantics clarification

The PKG fingerprint comparison treats an entry as unchanged only when its entry ID, known entry-name label, payload size, raw SHA-256 and encryption flag match. File offsets remain intentionally ignored because package layout can change between builds. A label mismatch is reported as a changed record rather than silently treated as identical. Content IDs are displayed for context but do not prevent comparison; callers should choose the two package reports deliberately. This remains raw stored-byte analysis, not decrypted-content or semantic comparison.


### Stable entry-table enumeration

The full entry-table reader now acquires its read-only source handle before inspecting the header and retains that handle through table enumeration. This closes the inspection-to-enumeration gap for same-length source rewrites on platforms honoring the read-sharing contract. It also explicitly rejects overlapping payload ranges before returning the inventory. The fingerprint service and plaintext metadata extractor inherit this stricter entry-table gate.


### Validated fingerprint report files

Raw-entry fingerprint JSON is now written through a bounded report-file service. Before publication it serializes to a same-directory temporary file, reopens the temporary report, rejects duplicate/case-variant or unsupported JSON properties, checks required schema fields and entry bounds, and runs the comparison service's full inventory invariant validation. Only after that round-trip succeeds is the report atomically moved into place. The reader can validate report structure and internal totals but cannot independently recompute raw payload hashes without the original PKG.

The writer/reader validation also observes cancellation while checking entry invariants, so a very large inventory does not force the UI to wait through a complete second validation pass after cancellation has been requested.


### Rechecking a saved inventory against its source

The report-file service also exposes an explicit source-verification operation. It re-fingerprints the selected PKG and compares source filename/length/content ID, summary counts and every entry's ID, label, offset, size, encryption flag and SHA-256. A report can therefore be checked after it has been moved or archived; structurally valid but altered hashes are rejected. This operation reads the source package again and does not modify it.

The WPF interface now includes **Verify PKG Report**. Select an archived fingerprint JSON report and its original PKG; the application recomputes the raw entry hashes and confirms the saved inventory matches exactly. The existing fingerprint cancellation control also cancels this re-verification operation.


### Offline comparison of saved reports

The PS4 PKG workflow can now compare two previously saved fingerprint JSON inventories directly. Both files are reopened and strictly validated before the entry-ID comparison runs. This avoids rereading and rehashing large PKG files when the user already has archived fingerprint reports from two builds. The output remains a raw stored-byte comparison and does not explain the semantic meaning of changed entries.
