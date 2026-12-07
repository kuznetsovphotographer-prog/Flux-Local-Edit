# Local Edit Setup EXE

Approved flow: a standalone Windows x64 wizard using the existing catalog and CCX, with Qwen selected by default and independent Fill, FLUX 3 and legacy FLUX.2 selections. Choose a destination for the NVIDIA Portable build or reuse a ComfyUI installation. FLUX.2 stays a separate panel. Personal preview only until the author verifies installation.

## Decisions

- Use a WinForms x64 executable on the Windows .NET Framework. Do not place a graphical wrapper around the existing BAT/PowerShell implementation: it would still fail with RemoteSigned. A generic MSI is possible, but custom downloads, verified manual imports and Creative Cloud elevation are a better fit for a small wizard.
- Keep Adobe installation in Adobe's agent. Do not elevate the entire wizard or change SmartScreen, execution policy, Adobe registration, or the computer's startup settings. Archive extraction and ComfyUI Python are launched directly without a console.
- Embed the validated catalog, Local Edit CCX, Fill converter and ComfyUI launcher. Model weights remain external; pin hashes and show disk requirements. Attended import for gated weights; no tokens or silent acceptance.
- Keep existing files and engines in place. Background downloads show progress, retain partial files, and support cancel before the Adobe stage. No local install, live UI control or upload is authorized for this preview.

## Visual brief

Native Windows installer: Segoe UI, white controls on off-white, a deep blue accent used only for the main action, ink text and muted blue-grey secondary text. Palette: `#FFFFFF` paper, `#F3F6FA` footer, `#17243C` ink, `#465773` secondary, `#1C54A6` action. Standard system focus, no decorative gradients. Product-specific hierarchy is the grouping by Photoshop panel and the running disk total.

```
Local Edit                     Windows / NVIDIA RTX
 [x] Qwen            │  ComfyUI
 [ ] FLUX.1 Fill     │  ( ) Use existing
 [ ] FLUX 3 Klein    │  ( ) Install Portable
 [ ] FLUX.2          │  [ folder        ] [ Browse ]
 ---------------------------------------------------
 [ download status / progress ]      [ Install ]
```

Verify the WinExe subsystem and resource contents, then use isolated fixtures for install planning, download verification, data validation and UI layout. Keep the final Adobe and GPU pass for the author's test. Unsigned preview may trigger normal Windows protections; no policy changes.
