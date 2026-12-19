# TT Games decoded-record asset identification

Porting Studio can now perform a conservative signature pass over numbered decoded records produced by **Extract & Decompress CC4**.

## Workflow

1. Inspect the DAT/HDR pair and extract only physical records already validated as in-bounds.
2. Decompress supported LZ2K, DFLT and ZLIB chunks into numbered `record-XXXXXXXX.decoded.bin` files.
3. Run `TtGamesDecodedAssetIdentifier` against that decoded-record directory.
4. Review `asset-identification.json` to see recognized signatures, suggested extensions, confidence, byte counts and SHA-256 provenance.

The identifier currently recognizes TT Games CC4/0TAD metadata, CC4 + paired HSER NuResource candidates, DDS, PNG, JPEG, GLB v2, ZIP, RIFF/WEBP, KTX2, plausible TGA headers, Ogg, FLAC, and text candidates for OBJ, MTL and glTF JSON. TGA/OBJ/MTL/glTF JSON are explicitly medium-confidence heuristics because they do not have a unique fixed binary signature.

## Safety and interpretation

- Reads only top-level files matching the extractor's numbered decoded-record naming convention.
- Rejects reparse points and empty records.
- Limits the inventory to 100,000 records and 2 GiB aggregate input.
- Reads at most 64 KiB per file for classification and streams SHA-256 over the full file with cancellation checks.
- Does not rename, rewrite, delete or extract archive contents.
- Unknown records are retained and reported as unknown; they are not assumed to be corrupt.
- Suggested extensions are metadata only. The original files remain `.decoded.bin`.
- A recognized signature is not proof of structural validity. Use the relevant dedicated parser/validator (DDS, GLB, ZIP, etc.) before conversion.

## Important limitations

This is the first asset-identification pass, not complete TT Games archive reconstruction. It does not yet resolve every physical record to its original archive path, parse every proprietary NuResource container, decode proprietary mesh/animation formats, decrypt PS4 PKG content, or create native Xbox 360 XPR/XG resources. Real LEGO Batman 3 DAT/HDR samples remain necessary to verify the mappings and signatures against production assets.
