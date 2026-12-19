# AssetScene dependency audit

The desktop **Audit AssetScene Dependencies** action reads an existing AssetScene v1 JSON file and writes a separate JSON audit report. It does not modify the source file.

The audit:

- Applies the core AssetScene structural and cross-reference validator.
- Inventories mesh, material, texture, skeleton and animation-clip nodes.
- Emits typed dependency edges for submesh material bindings, mesh skin skeletons, material texture slots and animation skeleton bindings.
- Resolves a reference only when exactly one target with the expected asset kind and ID exists. Missing and ambiguous references remain unresolved.
- Records the source filename and SHA-256, validation findings, graph nodes and graph edges.
- Writes through a temporary file and refuses to overwrite the source or an existing report. The UI exposes cancellation.

A dependency-closed and structurally valid AssetScene is still only an engine-neutral intermediate. This audit does not create native Xbox 360 XPR/XG resources, shader microcode, executable/runtime integration or a playable title package.
