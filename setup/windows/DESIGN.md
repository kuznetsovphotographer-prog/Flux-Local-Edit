# Windows setup: design and release checks

## Confirmed with the author

- Windows x64 with NVIDIA RTX; a user-owned Photoshop 25.0+ and Creative Cloud Desktop.
- One setup entry point, with Qwen selected by default and optional FLUX.1 Fill, FLUX 3 Klein and FLUX.2 Klein. Deselecting Qwen is allowed.
- FLUX.2 remains the original, separate Photoshop plugin. The other three model workflows are in Local Edit.
- One local ComfyUI on port 8188. Reuse an existing compatible installation when selected; install the pinned NVIDIA Portable build when there is none. No Stability Matrix dependency.
- Download only selected, missing weights. Show required space, pin source revisions, verify assets before use, retain existing files.
- Accepting Adobe prompts and third-party model access terms remains the user's action. No weights, credentials, driver installer or automatic startup service in the release.

## Decision log

- A single setup with selectable components beats a separate installer per model: it avoids duplicate runtimes, while the current per-model helpers are still useful for a manual setup.
- Use ComfyUI Portable and its embedded Python for a fresh setup. Reuse a user-selected Portable or standard Windows venv. A managed Desktop or other unusual launch configuration can keep its own startup; do not replace or silently migrate it.
- Keep the NVIDIA package pinned with its upstream digest. Launch only on loopback, never take over a port or interrupt another ComfyUI instance. Save launcher settings under the current user's LocalAppData, not in Program Files.
- For gated weights, accept a file the viewer downloaded from the original source, with pinned SHA-256. Use the existing FP8 converter for Fill with verified official weights. No unofficial unchecked mirror.
- Use UPIA only for the Adobe install step, requesting elevation there; run model downloads and engines without administrator rights.
- Start with source-level validation, test coverage for selection, no-clobber and startup, and a real ComfyUI node/loader check. Before replacing the stable public release, check the portable install and both Adobe panels on a clean Windows/RTX environment, including the first Generate after reopening Photoshop.
