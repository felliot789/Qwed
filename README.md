# Qwed

Qwed is a portable Windows app for local quiz practice. Choose a question format, capture one question, and read the answer in a small overlay. For supported calculations Qwed reads the values with Windows OCR and computes the result. Qwen3.5-4B reads other captures locally, including diagrams and pictures. You control scrolling, answer selection, and submission.

The reference for the capture cycle, answer formats, and overlay is [Seth at revision 1d08150](https://github.com/felliot789/Seth/tree/1d08150b969cdacdd348fb717a989d51cf9859e9).

## Download

Build the current Windows 10/11 x64 executable using the build instructions below.

[Download the previous Qwed.exe build from Google Drive](https://drive.google.com/file/d/1-YuT_0pc8L6xSyRKezHqjg_iORQhkQdw/view?usp=sharing) (3.46 GB, Windows 10/11 x64). Its expected SHA-256 is `739c0dcd8a5c35d2ec816329c21e75c643a32a400509b7f71c331edc5b8ad524`.

## Run

Copy the built **`Qwed.exe`** to a writable location on a Windows 10/11 x64 PC, including a USB drive, then double-click it. The EXE contains the runner, model, projector, llama.cpp, native runtime DLLs, and cleanup helper. Qwed uses the .NET Framework supplied with Windows. No installer, separate redistributable installation, administrator access, Python, API key, or internet connection is required to run it.

On launch, Qwed verifies and extracts its embedded files in the background using an owner-only temporary folder. Allow about 3.2 GB of temporary disk space in addition to the EXE. The first request that needs Qwen loads the model. Later model requests reuse the same server.

Press **Ctrl+Shift+Alt+K** to exit normally before moving the EXE or unplugging its drive. Exit stops the model server and removes the private runtime. On launch, Qwed tries to clean up its owned temporary runtime folders left by interrupted runs.

## Capture one question

Keep the question visible on the primary monitor. There are two capture modes.

| Mode | Capture | Result |
| --- | --- | --- |
| Single | Show the complete question and press Capture once. | Qwed reads the image and returns one answer. |
| Multi | Press Capture to add a view of the same question. Scroll manually and repeat until the prompt and all choices are covered. Press Send. | The model reads the ordered batch in one request and returns one answer for the whole question. |

Multi shows the number of collected views. Overlapping choices or table rows count once. At the eight-view limit the batch waits for Send or Cancel. Send consumes it even if inference fails. Cancel discards a pending batch or interrupts the active request. Exiting discards unsent views.

Qwed starts in **Table + Single**, matching Seth's shipped configuration. While idle, you can cycle the question format or toggle the capture mode. Either change clears the previous answer. Both selections lock while a batch is pending or a request is running. Repeated capture presses during inference do not queue another request. [Seth configuration](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/config.json) · [Capture cycle](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/main.py#L52-L200)

## Answer formats

You choose the format before capture. Include the entire question and any choices, including choices already marked on screen.

| Format | Displayed answer | Example |
| --- | --- | --- |
| MC | One option number, counting from 1. | `2` |
| MCMA | All correct option numbers in ascending order. | `1, 3, 5` |
| Table | One key per row, top to bottom. L and R identify the two answer columns. | `L, R, L` |
| Numeric | The value and its unit, when applicable. | `0.04 H` |

In Single mode, Qwed tries Windows OCR and local calculation for Numeric and MC. The calculator recognizes supported Indonesian transformer, coil, and moving-wire questions. MC requires visibly labeled numeric options and a unique match after unit conversion. Use Numeric for a worksheet question with no choices. The OCR path runs offline using an installed Windows OCR language.

A single usable OCR reading or an assumed physical condition gives **Uncertain** with the calculated value or option. Disagreement and unsupported questions go to Qwen, including graph images. Model answers display **Uncertain** with their keys, for example **Uncertain · 2**. A recognized blank capture gives **No answer**. Capture and model failures show an error. A retry starts with a fresh capture.

## Physics notebook

For a Single MC or Numeric question the calculator cannot solve, Qwed searches the OCR text and supplies up to three physics rules to Qwen with the image. Code converts the extracted quantities, applies a supported formula, and checks for a unique MC option. Answers based on values read only by Qwen show **Uncertain** with any available answer. This path lets inference finish. The 60-second target is for benchmark scoring.

The source notebook is `knowledge/physics/induction.json`. Its rules include textbook links, application conditions, and worked examples. Qwed loads it directly from the EXE. To use a different notebook, put a file named `Qwed.physics.json` beside your copy of `Qwed.exe` and relaunch. Copy the source notebook for a working example of schema 1. The overlay’s Ready status identifies an active custom pack or reports that Qwed rejected it and used the embedded notebook. Calculated rules must use a supported solver and pass their worked example. For text guidance, set `solver` to an empty string and include the example in `note`.

## Overlay and background use

Qwed starts in the background without a startup window, taskbar button, settings app, or tray icon. Press **Ctrl+Alt+D** once after launch to show the Ready overlay. The overlay also appears when a shortcut produces a result or status.

The overlay starts in **Full** at the upper-right corner. It lets clicks pass through, leaves keyboard focus with Chrome, and stays out of Qwed's captures. During inference it shows elapsed time. On success it shows just the answer keys. Long answers wrap and stay readable until the next capture or selection change.

Visibility cycles **Full → Hidden → Dot → Full**. Dot shows a three-pixel status light in the same position it occupies in Full. Returning to Full reveals the current result. The text shade cycles independently from white through three greys to black. [Seth overlay](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/overlay.py#L53-L146)

## Windows shortcuts

Shortcuts are fixed and fire once on release. Qwed reports any Windows registration conflicts in the overlay.

| Shortcut | Action |
| --- | --- |
| Ctrl+Alt+Q | Capture in Single or add a view in Multi |
| Ctrl+Alt+W | Send the Multi batch |
| Ctrl+Alt+E | Cancel the active request or discard the pending batch |
| Ctrl+Alt+A | Cycle MC → MCMA → Table → Numeric → MC |
| Ctrl+Alt+S | Toggle Single ↔ Multi |
| Ctrl+Alt+D | Cycle Full → Hidden → Dot → Full |
| Ctrl+Alt+Z | Cycle text shade |
| Ctrl+Shift+Alt+K | Exit Qwed and remove its extracted runtime |
| Ctrl+Shift+Alt+X | Trigger Ghost Protocol and delete the running copy of Qwed.exe |

## Portable runtime and removal

The distribution embeds the llama.cpp b12846 CPU runtime, the original Qwen3.5-4B Q4_K_M weights, and its vision projector converted to Q8_0. Together the weights and projector occupy about 3.10 GB. Qwed sends screenshots to one local llama.cpp server over loopback with an instance-specific key. [Qwen model card](https://huggingface.co/Qwen/Qwen3.5-4B)

The server uses a 12,288-token context and 280–448 image tokens per view. Direct single-image answers are capped at 128 output tokens. Notebook requests, tables, and batches have a 384-token reasoning budget, with a total output cap of 768 for notebook requests and 512 for tables and batches. Qwed uses a Q8_0 key cache and disables the RAM prompt cache and weight repacking. Outside the Single MC and Numeric path, model load has a 45-second deadline, single-image inference has a 140-second deadline, and batch inference has a four-minute deadline. Cancellation stops the server. The next capture reloads it. [llama.cpp server options](https://github.com/ggml-org/llama.cpp/blob/b12846/tools/server/README.md)

Captures and raw replies are kept in memory for the session. Seth saves both to disk. [Seth storage behavior](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/README.md#L128-L129)

**Ghost Protocol** on **Ctrl+Shift+Alt+X** cancels work, stops Qwed and its model server, and removes this copy of `Qwed.exe` and its private extracted runtime. Use normal exit to keep the executable.

Cleanup verifies its private marker, process identity, paths, and unchanged original executable before deletion. It refuses links rather than following them into unrelated data. The original EXE's containing folder is never deleted. Source code and independent copies are separate from the running distribution.

## Build and checks

Exit Qwed, then from this repository run `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1`. This uses Windows' C# compiler, verifies the model hashes, runs response/lifecycle, desktop, bundle-integrity, and disposable removal checks, and builds **`dist\Qwed.exe`**. Runtime build inputs live under `assets\runtime`; they are embedded in the output EXE and are not needed alongside it. Building and running do not download anything. The final EXE must remain below 4 GiB for Windows loader compatibility.

The large runtime files are not stored in the source repository. To build from a fresh clone:

1. Obtain the CPU x64 Windows runtime from [llama.cpp b12846](https://github.com/ggml-org/llama.cpp/releases/tag/b12846) and put its required DLLs and `llama-server.exe` under `assets\runtime\llama`, including the native Visual C++ runtime DLLs.
2. Download `Qwen3.5-4B-Q4_K_M.gguf` and `mmproj-F16.gguf` from [Unsloth's pinned revision](https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/tree/e87f176479d0855a907a41277aca2f8ee7a09523). Save the model as `assets\runtime\models\model.gguf`.
3. Convert the projector with the matching runtime tools: `llama-quantize.exe mmproj-F16.gguf assets\runtime\models\mmproj.gguf Q8_0 4`. Keep the quantizer outside the shipped assets.
4. Include the applicable runtime and model licenses. `build.ps1` checks the required filenames and both final model hashes. Projector provenance and its original hash are recorded in `assets\runtime\models\SOURCE.txt`.

After building, run `.\.qwed-build\StandaloneChecks.exe .\dist\Qwed.exe --live` to check startup from a separate directory, automatic extraction, native dependency locations, real inference, normal cleanup, and Ghost removal while preserving neighboring files. Its test copies and temporary files stay under `.qwed-build`.

For nine synthetic cases covering English, Bahasa Indonesia, MCMA, tables, two views, a spatial diagram, and a blank capture, run `.\.qwed-build\LiveQwenChecks.exe .\assets`. These checks assess basic operation, not general quiz accuracy or difficult diagram understanding.
