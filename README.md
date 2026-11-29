# Qwed

Qwed is a portable Windows app for local quiz practice. Choose a question format, capture one question, and read the answer in a small overlay. Qwed sends the images to local Qwen. You control scrolling, answer selection, and submission.

The reference for the capture cycle, answer formats, and overlay is [Seth at revision 1d08150](https://github.com/felliot789/Seth/tree/1d08150b969cdacdd348fb717a989d51cf9859e9).

## Download

[Download the standalone Qwed.exe from Google Drive](https://drive.google.com/file/d/1-YuT_0pc8L6xSyRKezHqjg_iORQhkQdw/view?usp=sharing) (3.46 GB, Windows 10/11 x64). After downloading, you can verify its SHA-256 against the locally built file: `739c0dcd8a5c35d2ec816329c21e75c643a32a400509b7f71c331edc5b8ad524`.

## Run

Copy the downloaded **`Qwed.exe`** to a writable location on a Windows 10/11 x64 PC, including a USB drive, then double-click it. The EXE contains the runner, model, projector, llama.cpp, native runtime DLLs, and cleanup helper. Qwed uses the .NET Framework supplied with Windows. No installer, separate redistributable installation, administrator access, Python, API key, or internet connection is required to run it.

On launch, Qwed verifies and unpacks its embedded files into an owner-only private temporary folder. Preparation has a progress indicator and can be cancelled. Allow about 3.5 GB of temporary disk space in addition to the EXE. No manual extraction is needed.

Qwed then starts in the notification area. Double-click its tray icon to choose a monitor or crop, adjust opacity, and rebind shortcuts. Right-click the icon for Capture, Send, Cancel, Settings, or Exit. Use Exit before moving the EXE or unplugging its drive. The first capture loads Qwen; later captures reuse the same server.

**Settings apply to the current run only.** Every launch starts with the defaults, including an unassigned Ghost Protocol shortcut. Captures, model replies, and settings stay in memory; no settings file is saved. Exit stops the model server and removes the private runtime after the app closes. On the next launch, Qwed also attempts to clean its stale owned runtime folders left by an interrupted run.

## Capture one question

Choose a Windows monitor or crop and keep the question visible there. Qwed itself can stay minimized. There are two capture modes.

| Mode | Capture | Result |
| --- | --- | --- |
| Single | Show the complete question and press Capture once. | Qwen reads that image immediately and returns one answer. |
| Multi | Press Capture to add a view of the same question. Scroll manually and repeat until the prompt and all choices are covered. Press Send. | Qwen reads the ordered batch in one request and returns one answer for the whole question. |

Multi shows the number of collected views. Overlapping choices or table rows count once. The default limit is eight views, configurable from two to sixteen. At the limit the batch waits for Send or Cancel. Send consumes it even if inference fails. Cancel discards a pending batch or interrupts the active request. Exiting discards unsent views.

Qwed starts in **Table + Single**, matching Seth's shipped configuration. While idle, you can cycle the question format or toggle the capture mode. Either change clears the previous answer. Both selections lock while a batch is pending or a request is running. Repeated capture presses during inference do not queue another request. [Seth configuration](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/config.json) · [Capture cycle](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/main.py#L52-L200)

## Answer formats

You choose the format before capture. Qwen answers the entire question, including choices already marked on screen.

| Format | Displayed answer | Example |
| --- | --- | --- |
| MC | One option number, counting from 1. | `2` |
| MCMA | All correct option numbers in ascending order. | `1, 3, 5` |
| Table | One key per row, top to bottom. L and R identify the two answer columns. | `L, R, L` |

Missing content, an ambiguous answer, a table with a different number of answer columns, or model confidence below the default 0.85 gives **Uncertain**. A screen without a question gives **No answer**. A capture or model failure shows an error. A retry starts with a fresh capture. [Seth answer contract](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/inference.py#L39-L107)

Confidence is the model's own estimate. A high score can accompany a wrong answer; it is not a measured accuracy guarantee.

## Overlay and background use

Qwed runs in the Windows notification area. The tray icon reopens settings or exits the runner. Windows global shortcuts work while Chrome has focus, including ordinary F11 fullscreen. A webpage granted Keyboard Lock permission or kiosk/lockdown software may affect shortcut delivery and requires separate testing. [Chrome Keyboard Lock](https://developer.chrome.com/docs/capabilities/web-apis/keyboard-lock)

The overlay starts in **Full** at the upper-right corner. It lets clicks pass through, leaves keyboard focus with Chrome, and stays out of Qwed's captures. During inference it shows elapsed time. On success it shows just the answer keys. Long answers wrap and stay readable until the next capture or selection change.

Visibility cycles **Full → Hidden → Dot → Full**. Dot shows a three-pixel status light in the same position it occupies in Full. Returning to Full reveals the current result. The text shade cycles independently from white through three greys to black. An opacity slider in settings adjusts both visible modes for this run. [Seth overlay](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/overlay.py#L53-L146)

## Windows shortcuts

Each shortcut fires once on release. Defaults use left-hand keys on a standard US keyboard. None appears in Chrome's documented Windows bindings. All seven defaults and the suggested removal shortcut registered successfully with Chrome running on the development PC. Qwed reports registration conflicts and lets you rebind every action in Settings. Extensions or other applications can reserve their own shortcuts. [Chrome keyboard shortcuts](https://support.google.com/chrome/answer/157179?hl=en)

| Shortcut | Action |
| --- | --- |
| Ctrl+Alt+Q | Capture in Single or add a view in Multi |
| Ctrl+Alt+W | Send the Multi batch |
| Ctrl+Alt+E | Cancel the active request or discard the pending batch |
| Ctrl+Alt+A | Cycle MC → MCMA → Table → MC |
| Ctrl+Alt+S | Toggle Single ↔ Multi |
| Ctrl+Alt+D | Cycle Full → Hidden → Dot → Full |
| Ctrl+Alt+Z | Cycle text shade |
| User-assigned shortcut; suggested Ctrl+Alt+Shift+X | Trigger Ghost Protocol; unassigned until enabled in Settings |

## Portable runtime and removal

The distribution is one Windows x64 EXE that launches offline. It embeds llama.cpp b12846 CPU runtime, a Qwen vision GGUF, and its matching projector as streamed payload data. A single local llama.cpp server handles every request on loopback with an instance-specific key. The model is Qwen3.5-4B Q4_K_M. Its weights and projector together occupy about 3.41 GB before the rest of the runtime. The model server used approximately 6 GB of RAM in local checks, so available memory matters as well as disk space.

Reasoning is enabled with a separate 512-token limit that leaves room for the final answer. Inference speed depends on the host CPU; an individual question can take over two minutes. Cancel stops the request. Model loading allows five minutes for slower drives, and an inference request times out after four minutes. [Qwen generation guidance](https://huggingface.co/Qwen/Qwen3.5-4B#best-practices)

Captures and raw replies are kept in memory for the session. Seth saves both to disk. [Seth storage behavior](https://github.com/felliot789/Seth/blob/1d08150b969cdacdd348fb717a989d51cf9859e9/README.md#L128-L129)

**Ghost Protocol** is a one-trigger uninstall. Assign its shortcut in Settings on each run. Activating it cancels work, stops Qwed and its model server, and removes the original EXE plus the entire private extracted runtime, including models, DLLs, and cleanup files. Other files beside the EXE are preserved. No saved settings need removal. Windows can retain its own execution records, and backups or independent copies can survive removal. A portable app cannot guarantee zero traces across the machine.

Cleanup verifies its private marker, process identity, paths, and unchanged original executable before deletion. It refuses links rather than following them into unrelated data. The original EXE's containing folder is never deleted. Source code and independent copies are separate from the running distribution.

## Build and checks

Exit Qwed, then from this repository run `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1`. This uses Windows' C# compiler, verifies the model hashes, runs response/lifecycle, desktop, bundle-integrity, and disposable removal checks, and builds **`dist\Qwed.exe`**. Runtime build inputs live under `assets\runtime`; they are embedded in the output EXE and are not needed alongside it. Building and running do not download anything. The final EXE must remain below 4 GiB for Windows loader compatibility.

The large runtime files are not stored in the source repository. To build from a fresh clone, obtain the CPU x64 Windows runtime from [llama.cpp b12846](https://github.com/ggml-org/llama.cpp/releases/tag/b12846), place its required DLLs and `llama-server.exe` under `assets\runtime\llama`, and place the matching Q4_K_M model and F16 projector from the pinned model revision below under `assets\runtime\models` as `model.gguf` and `mmproj.gguf`. The native Visual C++ runtime DLLs required by the llama build must also be placed in `assets\runtime\llama`; the build checks required filenames and both model hashes. Include the applicable runtime and model licenses in their respective folders.

After building, run `.\.qwed-build\StandaloneChecks.exe .\dist\Qwed.exe --live` to check startup from a separate directory, automatic extraction, native dependency locations, real inference, normal cleanup, and Ghost removal while preserving neighboring files. Its test copies and temporary files stay under `.qwed-build`.

For the four synthetic question cases alone, run `.\.qwed-build\LiveQwenChecks.exe .\assets`. These checks assess basic operation, not general quiz accuracy.

The packaged 4B model passed all four synthetic cases with bounded reasoning, taking approximately 85–130 seconds per answer on the development PC. The smaller 2B model failed basic cases and is not included. Other PCs and real quiz pages still require testing.

Model and projector come from [Unsloth Qwen3.5-4B-GGUF revision e87f176](https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/tree/e87f176479d0855a907a41277aca2f8ee7a09523). The SHA-256 hashes are pinned in `build.ps1`. [llama.cpp b12846](https://github.com/ggml-org/llama.cpp/releases/tag/b12846) and the model carry their license files in the embedded runtime.
