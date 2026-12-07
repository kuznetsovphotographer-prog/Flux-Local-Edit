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

## Model installation from the Photoshop panel

- Put "Установить модель" between the model name and Generate. Its own button surface matches Generate; the left group wraps before the title and button can collide. Show it only if ComfyUI's loader lists confirm a missing required file. Do not infer missing files from an offline or unsupported API. Recheck on model change, focus and periodically so completed installs remove the button.
- UXP cannot pass process arguments. Use three small packaged native Windows launchers with fixed model IDs instead of a registry URL protocol or shell script. They open the per-user managed copy of LocalEditSetup.exe with one fixed model and without Adobe, ComfyUI installation, or automatic downloads. Photoshop can ask for launch consent; the installer always waits for the user's download confirmation.
- Save the resolved ComfyUI and the selected model library in the profile before long downloads; migrate a prior saved overlay and recognize the managed Portable layout. Do not guess a custom external path if there is no recorded setting. Model-only mode requires an existing runtime and must never install Portable or a Photoshop panel.
- Compile both the EXE and matched CCX as 0.6.2 for the author's local preview. Keep the original standalone FLUX.2 panel and stable public release unchanged. Test with fake loader responses and staged paths; manual Photoshop consent remains a host check.
