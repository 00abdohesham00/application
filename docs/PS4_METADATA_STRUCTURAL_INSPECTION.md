# PS4 metadata structural inspection

The compatibility analyzer performs bounded, read-only inspection of selected PS4
metadata and container headers. It does not extract archives, decrypt PFS or PKG
payloads, validate SELF signatures, or convert executables.

## PARAM.SFO string-field validation

For each supported PSF string entry (format `0x0204`), the analyzer:

- Requires a non-empty declared string payload.
- Requires the final declared byte to be NUL.
- Rejects embedded NUL bytes before the final terminator.
- Decodes the bytes before the terminator using strict UTF-8, including fields not
  selected for display in the report.
- Displays only the small allowlist of human-readable metadata keys.

Binary fields and 32-bit integer fields retain their separate format-specific bounds.
The entire SFO is limited to the existing 16 MiB structural-inspection ceiling, and
index/table offsets and each data allocation are checked before use.

These checks establish structural consistency only. They do not establish that a
title is compatible with Xbox 360 or that encrypted/signature-protected content can
be consumed by another platform.
