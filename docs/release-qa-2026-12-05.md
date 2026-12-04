# Release check, 5 December 2026

A pass before 1.6.0, on `feature/kimi-fixes` at c3733a65 plus the release preparation in this working tree.
It covers the code since 1.5.1 with the unit suites, unused-code and XML-documentation checks, and targeted live
runs on Qwen 3.8, Claude Haiku 5.5, Kimi K3.1 Pro and the default free Nemotron service. The Kimi model and
effort changes get request-level checks, not just a look at the model's reply.

## In short

| Check | Result |
|---|---|
| Unit suites on the final tree | App 475 of 475; Core 1,823 passed, 57 opt-in skipped, 0 failed (1,880 total) |
| Unused members and imports | Clean: IDE0051, IDE0052, IDE0060 and IDE0005, 581 files, no changes needed |
| XML documentation | Solution build succeeded with 0 warnings and 0 errors, apart from the deliberately suppressed incomplete-parameter lists described below |
| Live reply room, tools and effort | All four providers passed |
| Real image edit and SVG render tasks | All four providers passed; output files, dimensions and unchanged sources verified |
| Real video edit and scan tasks | All four providers passed; output durations verified |
| Unity 2048 follow-up on `00ff9882` | Kimi K3.1 Pro, Qwen 3.8 and Claude Haiku 5.5 passed; all built and smoke-tested a Windows game |
| Portable `publish/Sloperator.exe` | Built successfully; version 1.6.0.0; 30,998,337 bytes (29.56 MiB) |

No credentials are in the release changes or this report. The isolated CLI roots used for the live runs were
deleted afterward. `git -c core.whitespace=cr-at-eol diff --check` is clean.

## Clean-up

The unused-code check was:

```sh
dotnet format Sloperator.slnx analyzers --no-restore --verify-no-changes \
  --diagnostics IDE0051 IDE0052 IDE0060 IDE0005 --severity info --verbosity detailed
```

It formatted 0 of 581 files and exited successfully. Three documentation problems were then fixed, with no
behaviour changes:

- `MainWindowViewModel.Server.cs`: qualify the `AutoPick` documentation reference so the compiler resolves it.
- `TextEdit.cs`: move the `Paragraphs` summary from `AppendToBody` to the method it describes.
- `UinputInput.cs`: use a code span for the constructor's `desktop` argument in a class-level remark, rather than
  a `paramref` that is not in scope there.

The final documentation build used `GenerateDocumentationFile=true`, with CS1591 and CS1573 suppressed. Those
two are the project's many pre-existing missing or incomplete parameter lists; this pass did not mass-edit them.
With those lists suppressed, the whole solution, including the Linux project, built with 0 warnings and 0 errors.

The shell did not export `ProgramData` or `ProgramFiles`, which made NuGet restore fail in
`XPlatMachineWideSetting` with `Value cannot be null (Parameter 'path1')`. Supplying the normal Windows values
for those two variables fixed restore without any project or dependency change. The final tests, documentation
build and publish all used the existing portable .NET SDK and package cache.

## Live protocol and effort checks

`ReplyRoomLiveTests.A_run_asks_for_reply_room_and_the_server_takes_it` made a real tool-calling run on each
provider. Every run listed a directory, completed with `done`, sent `max_tokens: 64000`, and received HTTP 200
for both chat requests.

The new opt-in `EffortLiveTests.The_probe_and_auto_and_manual_effort_requests_agree` checks the model list and
the serialized request bodies. On Kimi its model was left empty, so this also checked the automatic model pick.
The test remains in the suite for future live checks and skips when `BB_LIVE_URL` is not set.

| Provider | Model used | Reported context | Levels listed | Auto effort sent | Manual Low sent |
|---|---|---:|---|---|---|
| Local LM Studio | `qwen3.8-27b@q6_k_xl` | 100,000 | None | No effort field | Not applicable |
| Anthropic | `claude-haiku-5-5` | 1,000,000 | Low, Medium, High, Extra high, Max | Medium | Low |
| Moonshot | `kimi-k3.1-pro` | 1,048,576 | Low, High, Max | **High** | **Low** |
| Kilo, free | `nvidia/nemotron-3.5-super-vl:free` | 1,000,000 | Low, Medium, High, Extra high, Max | Medium | Low |

Kimi's automatic pick was regular `kimi-k3.1-pro`, not Highspeed. Its Medium Auto floor resolved to High, and a
manual Low remained Low; both requests returned HTTP 200. Qwen still sends no effort when its server advertises
none, and the other providers keep their declared behaviour.

Nemotron used the default free Kilo gateway throughout. It was not rate-limited, so OpenRouter was not needed.

## Real media tasks on each model

Each provider used the debug CLI with Auto effort, an isolated root and screen capture disabled. For the first
task the model had to call `edit_picture` to crop a 640x480 PNG at (40, 30, 320, 240), resize the crop to 160x120
and save WebP, then call `render` on an existing SVG to make a 320x240 PNG. Shell, Python and writing a substitute
editing script were disallowed.

| Provider | Model calls | Tool calls | Tool errors | Run time | Result |
|---|---:|---:|---:|---:|---|
| Qwen 3.8 | 5 | 7 | 0 | 92 s | Pass |
| Claude Haiku 5.5 | 3 | 2 | 0 | 10 s | Pass |
| Kimi K3.1 Pro | 3 | 2 | 0 | 23 s | Pass |
| Nemotron, free | 2 | 2 | 0 | 16 s | Pass |

Qwen's extra calls listed the folder and maintained its plan; Nemotron issued the two independent media calls
together. All four edited WebPs are 160x120 and all four rendered PNGs are 320x240, nonblank and readable. The
source PNG hashes are unchanged.

The second task required `video action=edit` to make a one-second MP4 from the rendered picture, another
`action=edit` to cut it at 0.25 seconds to a 0.5-second MP4, then `action=scan` on the cut.

| Provider | Model calls | Video calls | Tool errors | Run time | Result |
|---|---:|---:|---:|---:|---|
| Qwen 3.8, retry | 4 | 3 | 0 | 43 s | Pass |
| Claude Haiku 5.5 | 4 | 3 | 0 | 9 s | Pass |
| Kimi K3.1 Pro | 4 | 3 | 0 | 36 s | Pass |
| Nemotron, free | 4 | 3 | 0 | 22 s | Pass |

Claude also made two plan calls, not counted in the video-call column. Every first MP4 is 320x240 at 30 fps with
30 frames; every cut has 15 frames. Independent MP4-header reads measured 1.002667 seconds before the cut and
0.512 seconds after it (the container's 0.5-second presentation duration plus its timescale rounding). Every scan
returned the frames and reported silent sound, no cut and no unexpected movement.

Qwen's first video attempt stopped before a model call because its server did not answer the connection. A health
check then returned HTTP 200 and the retry passed. No provider or tool failure remained after that transient
connection failure.

## Unity 2048 on Kimi, Qwen and Haiku

A follow-up on release commit `00ff9882` ran `scripts/unity2048-test.ps1` sequentially on all three requested
models, using Unity 6000.3.10f1, Auto effort and a fresh isolated root for each. Every model created its own
project, played in the Editor's Play mode with real arrow-key and R input while watching the Game view, reached
the score target, checked the movement, merge, spawn, scoring, Game Over and reset rules, made a Windows build,
and launched it for a real-input smoke test. The Kimi and Qwen runs are in `.dev/unity2048-archive`; Haiku's is
in `.dev/game2048`. Their `Unity2048.exe` files were independently checked on disk after the runs.

| Provider | Run ID | Wall time | Model calls | Tool calls | Tool errors | Resets / reconnects | Result |
|---|---|---:|---:|---:|---:|---:|---|
| Kimi K3.1 Pro | `20261205-012409-unity` | 57 min 52 s | 149 | 176 | 13 | 0 / 0 | Pass |
| Qwen 3.8 | `20261205-022205-unity` | 2 h 22 min 7 s | 198 | 215 | 5 | 6 / 2 | Pass |
| Claude Haiku 5.5 | `20261205-044416-unity` | 31 min 52 s | 94 | 108 | 2 | 0 / 0 | Pass |

Kimi reached 132, checked Game Over and R, fixed the game-over hover contrast and empty-cell contrast, then
retested them. Its build passed merge, scoring and reset checks. Qwen reached 132, checked Game Over at 668 and
R, fixed several input and movement defects in its own game, and checked moves, merging and R in the build. Its
six context resets all had handoff notes, and both brief server disconnections recovered. Haiku reached 128,
then continued to 2420 while filling the board to Game Over; it found no game-code bug and checked a move and
spawn in the build. All three closed their game and Unity Editor. The remaining `unity.exe` process is Unity
Hub's pre-existing background service, not an Editor left open. The temporary credential-bearing roots were
deleted, and no supplied key appears in the retained test output.

## Published executable

`scripts/publish.ps1` completed successfully and produced the single-file Windows x64 executable. Its file version
is **1.6.0.0**, its product version is `1.6.0+c3733a651f8138da2628f9ad207896529118d8af`, and its size is
**30,998,337 bytes (29.56 MiB)**. SHA-256:
`9EDDA81C10F04B8D03C9EEFB9B38B6795A0A198A67888F7BD15F9B2F15C8C0E7`.

The publish log contains no compiler warnings, trim warnings or errors. It does repeat the known `NU1903`
high-severity advisory for `Microsoft.DotNet.ILCompiler` 10.0.13 (`GHSA-p3jp-9v83-76w9`), restored by the SDK
for the temporary project used to run `scripts/pack-runtime.cs`. This packaging-tool advisory remains open;
the release does not add or change a package dependency.

## Not covered here

This was a Windows-only, targeted compatibility pass, not an exhaustive drive through every editor feature added
since 1.5.1. Linux desktop interaction and `scripts/publish.sh` were not exercised on Linux (the Linux project did
compile in the solution build). ComfyUI/GPU generation, second-monitor input, and the other live tests that need
external programs or fixtures were not run. The default suites' 57 skips are the opt-in tests without
those fixtures or credentials.
