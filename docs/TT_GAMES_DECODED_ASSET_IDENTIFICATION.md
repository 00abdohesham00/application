# TT Games decoded-record asset identification

Porting Studio can now perform a conservative signature pass over numbered decoded records produced by **Extract & Decompress CC4**.

## Workflow

1. Inspect the DAT/HDR pair and extract only physical records already validated as in-bounds.
2. Decompress supported LZ2K, DFLT and ZLIB chunks into numbered `record-XXXXXXXX.decoded.bin` files. The decoded manifest also carries any resolved CC4 logical-name mappings associated with each physical record, including the research-derived mapping method.
3. Run `TtGamesDecodedAssetIdentifier` against that decoded-record directory.
4. Run the identifier against the original decoded output folder (keep its `manifest.json` beside the numbered files). When present, the identifier validates each manifest entry and matches the decoded file name, unpacked byte count and output SHA-256 before restoring the original DAT payload offset, stored/unpacked sizes, codec, chunk count and stored SHA-256 into the asset finding. Review `asset-identification.json` for format results, restored source provenance, logical filename mapping hints and grouped totals.

The identifier currently recognizes TT Games CC4/0TAD metadata, CC4 + paired HSER NuResource candidates, validated NuTextureSheet v4/v5 tables, DDS, structurally validated PNG, JPEG, GLB v2, ZIP, RIFF/WEBP, KTX2, plausible TGA headers, Ogg, FLAC, and text candidates for OBJ, MTL and glTF JSON. TGA/OBJ/MTL/glTF JSON are explicitly medium-confidence heuristics because they do not have a unique fixed binary signature.

## Safety and interpretation

- Reads only top-level files matching the extractor's numbered decoded-record naming convention.
- Rejects reparse points and empty records.
- Limits the inventory to 100,000 records and 2 GiB aggregate input.
- Reads at most 64 KiB per file for classification and streams SHA-256 over the full file with cancellation checks.
- Does not rename, rewrite, delete or extract archive contents.
- Unknown records are retained and reported as unknown; they are not assumed to be corrupt.
- Suggested extensions are metadata only. The original files remain `.decoded.bin`.
- The decoded manifest is treated as untrusted input: unsupported schema, malformed/duplicate entries, invalid hashes, or decoded-file size/hash mismatches cause source provenance to be withheld and reported as warnings. A matching output hash verifies the decoded file against the manifest; it does not independently re-read the source DAT or prove original game filenames.
- The WPF result summary reports decoded-manifest matches and the number of attached logical filename hints.
- Logical archive paths are preserved as metadata only. They are not used as output paths, and a mapping method such as `chunk2-index-hint` or `name-crc` is a research-derived candidate, not proof of the original on-disc path.
- The identifier performs format-specific structural validation after signature detection for DDS, PNG, GLB v2 and supported TT Games NuTextureSheet records. PNG inspection walks the complete chunk stream, validates ordering and dimensions, and verifies every chunk CRC; it does not inflate IDAT pixels. TSH inspection delegates to the v4/v5 reader to validate the supported table, entry count, UV bounds, crop rectangles and embedded DDS header; the surrounding NuResource header is still only signature-checked. GLB inspection checks version, exact declared file length, first JSON chunk type/alignment/bounds and (when inside the 64 KiB prefix) the glTF 2.x `asset.version` declaration, then walks every GLB chunk header in the full file (capped at 100,000 chunks) and rejects truncated headers, misaligned chunks and payloads extending beyond the file. DDS inspection walks the full header and validates declared dimensions, mip/resource metadata and recognized format payload bounds; truncated payloads are classified separately. DDS pixel decoding and Xenos layout are not performed by the identifier. Malformed PNG, TSH, GLB and DDS candidates are labeled separately and suggested as `.bin`. ZIP/KTX2/JPEG remain signature-only in this pass.

## Important limitations

This is the first asset-identification pass, not complete TT Games archive reconstruction. It does not yet prove every physical-to-logical mapping against a real title sample, parse every proprietary NuResource container, decode proprietary mesh/animation formats, decrypt PS4 PKG content, or create native Xbox 360 XPR/XG resources. Real LEGO Batman 3 DAT/HDR samples remain necessary to verify the mappings and signatures against production assets.


## Bounded NuTextureSheet table discovery

The decoded-asset inventory invokes the existing bounded NuTextureSheet reader for every CC4/HSER NuResource candidate, rather than requiring the `HSXT` table marker to appear inside the inventory's 64 KiB signature prefix. The reader retains its own bounded table search (up to 16 MiB) and full structural checks. A CC4/HSER signature remains only a candidate: records without a supported, structurally valid TSH table remain explicitly classified by the reader's malformed/unsupported result or as an unvalidated NuResource candidate. This does not decode general NuResource section directories or prove resource-runtime compatibility.
