# Release check, 5 December 2026

A pass before 1.6.0, on `feature/kimi-fixes` at 07d70005 plus the DDS, sub-half-second split and Windows
title-bar fixes and regression tests in this working tree.
It covers the code since 1.5.1 with the unit suites, unused-code and XML-documentation checks, targeted live
runs on Qwen 3.8, Claude Haiku 5.5, Kimi K3.1 Pro and the default free Nemotron service, and a desktop-driven
editor pass in an isolated portable app. The Kimi model and effort changes get request-level checks, not just a
look at the model's reply.

## In short

| Check | Result |
|---|---|
| Unit suites on the final tree | App 476 of 476; Core 1,826 passed, 57 opt-in skipped, 0 failed (1,883 total) |
| Unused members and imports | Clean: IDE0051, IDE0052, IDE0060 and IDE0005, 583 files, no changes needed |
| XML documentation | Solution build succeeded with 0 warnings and 0 errors, apart from the deliberately suppressed incomplete-parameter lists described below |
| Live reply room, tools and effort | All four providers passed |
| Real image edit and SVG render tasks | All four providers passed; output files, dimensions and unchanged sources verified |
| Real video edit and scan tasks | All four providers passed; output durations verified |
| Unity 2048 follow-up on `00ff9882` | Kimi K3.1 Pro, Qwen 3.8 and Claude Haiku 5.5 passed; all built and smoke-tested a Windows game |
| Desktop editor workflows | Image, Web, video, audio, animated GIF and scene overlays, undo, export and restart persistence passed; DDS error handling, sub-frame splitting and the Windows title bar were fixed and retested |
| Portable `publish/Sloperator.exe` | Built successfully; version 1.6.0.0; final size and hash below |

No credentials are in the release changes or this report. The isolated CLI roots used for the live runs were
deleted afterward. `git -c core.whitespace=cr-at-eol diff --check` is clean.

## Clean-up

The unused-code check was:

```sh
dotnet format Sloperator.slnx analyzers --no-restore --verify-no-changes \
  --diagnostics IDE0051 IDE0052 IDE0060 IDE0005 --severity info --verbosity detailed
```

It formatted 0 of 583 files and exited successfully. Three documentation problems were then fixed, with no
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

## Desktop editor pass

The portable app was exercised through its actual Windows UI with its own executable and isolated
`SloperatorData` folder. This covered the picture editor and inspector, Web preview, video clip editing, sound
controls, title outlines, trim/freeze undo, and MP4, GIF, upright/square and WAV exports. Files were imported
through Explorer and the app's own file dialogs; timeline edits were made with real mouse and keyboard input.
Exported media was also decoded or probed independently rather than accepted only because the UI reported
success.

The additional overlay and timing checks covered:

- A 12-second, 44.1 kHz mono WAV with beats every 0.5 seconds was imported through **New sound → File…**. Its
  waveform and beat ticks appeared. Dragging a title from 5 seconds snapped it to the later beat at exactly
  2.5 seconds in the saved storyboard, rather than merely to a clip boundary.
- A two-second SMIL SVG scene was added through the app's agent workflow as a full-frame overlay. Preview frames
  at 0 and 1 seconds showed the expected dark/bright states and left/right circle positions. Independently decoded
  MP4 frames 0, 15, 30 and 45 confirmed the fade, colour change and ping-pong movement. The first cold preview
  needed its scene render to finish; revisiting the frame rendered correctly.
- A bright-green picture with a red circle and blue rectangle was added through the agent with key `#00FF00`.
  Preview and exported frame 30 retained the icon and underlying animated scene but removed the green background.
  Green-screen keying is not exposed in the ordinary overlay desktop menu, so this path used the app's agent
  rather than editing the storyboard by hand.
- Move-to-playhead, duration, centre/top placement, duplication, delete, run-to-end duplication and their undo
  operations all preserved or restored the expected saved values. A duplicated keyed picture retained its key.
  Shortening the animated scene to one second revealed the underlying clip at 1 second while the keyed picture
  remained; undo restored the two-second scene.
- The final **Make the video** completed normally. Its MP4 is 142,485 bytes, 320x240 at 30 fps with 61 video
  frames (2.033333 seconds of video samples), plus a 48 kHz audio track and a 2.047979-second container duration.
- Closing and relaunching the app, reopening the session through **History**, and seeking to 1 second preserved
  the storyboard, overlays and correct rendered result. Playback then advanced through the animated fade-out and
  reached the two-second end normally.

Direct SVG file drops go to chat because SVG is intentionally not in `Storyboard.PictureExtensions`; this was not
counted as a defect. The log retains the known end-of-video frame-save IOException from 07:36 and the 12:13
`EntryPointNotFoundException` that was fixed and retested below. No new error appeared during the subsequent GIF,
image-version, clip-control, fade, valid frame-save or repaired title-bar checks. Audio tracks, waveform and timing
were checked, but audible output was not subjectively assessed.

### DDS inspector fix and regression tests

Desktop picture inspection exposed a null-reference failure for a valid uncompressed DDS variant that Windows'
DDS decoder does not support. `UprightPicture` now turns a null `PictureFile.Readable` result into the clear
message **"Nothing on this PC can read this picture."** instead of passing the unreadable bytes on to Avalonia.
The File inspector test verifies the friendly message and no picture for that DDS; the Core test verifies that a
compressed DXT1 DDS still decodes to the expected red/blue pixels through Windows and becomes a readable PNG.
Both targeted tests passed, and the final complete suites above include them.

### Sub-half-second split fix

A desktop split of a file-backed 0.5125-second clip initially could not preserve both halves: the shared
0.5-second minimum was too coarse. `Storyboard` now permits file- and scene-backed shots down to one frame while
keeping the 0.5-second minimum for generated shots. The regression is in `VideoTests`; the real UI split preserved
0.2375 and 0.275 seconds, and the joined MP4 was independently probed successfully.

### Animated GIF and picture-version checks

An eight-frame, 100-ms-per-frame transparent GIF was attached through the native file dialog and added by the
app's agent as overlay `o5`, starting at 0 seconds for two seconds in the centre, with no colour key. The existing
four clips and `o1`–`o4` remained intact. **Make the video** succeeded; the independently probed MP4 was 147,523
bytes, 320x240 at 30 fps, with 61 video frames, 2.033300 seconds of video and a 2.047979-second audio/container
duration. Decoded frames showed the GIF shapes moving with the underlying video visible through their transparent
areas. The test overlay was then removed through its menu.

The Image editor imported a transparent PNG unchanged, then **Turn right** and **Mirror** created versions 2 and
3 with the checkerboard still visible. Independent pixel checks found the first version byte-identical to its
source, version 2 exactly a right turn and version 3 exactly a mirror. All three retained 21,935 fully transparent
pixels and no partially transparent pixels; their dimensions were 240x160, 160x240 and 160x240 respectively.

### Clip controls, fades and frame saving

Real clip-menu checks saved and then undid speed 2x, reverse, volume 25%, mute, Black and white (`color.look: bw`),
Brighter (`color.brightness: 0.1`), slow zoom from scale 1 to 1.25, Whole with black bars (`fit: fit`), and Dissolve
with `transitionSeconds: 0.5`. The custom dissolve reduced the four-clip timeline to 1.8 seconds as expected.
Video-row fade-in and fade-out each changed from their default null value to 0 and returned to null after undo.
**Save this frame as a picture** at the valid 0:00.0 position created `Desktop video at 0-00.0/Frame.png` and opened
the Image editor workflow without a new error. Cleanup left four 0.5-second, unmodified clips and overlays `o1`–`o4`.

### Windows title-bar crash fix

At 12:13, **System → Minimize** crashed the portable app with `EntryPointNotFoundException` in
`Native.PostMessage`. The source-generated `LibraryImport` looked for `PostMessage`, but user32 exports
`PostMessageW`. `Native.cs` now names that entry point explicitly. `WindowsNativeTests` reproduced the exception
before the fix and passes afterward. With the rebuilt executable, the real title-bar System menu minimized and
restored the window normally without another error.

## Published executable

`scripts/publish.ps1` completed successfully and produced the single-file Windows x64 executable. Its file version
is **1.6.0.0**, its product version is `1.6.0+07d70005c6a06e7fd61da0bc6ad173b64f13810c`, and its size is
**30,998,337 bytes (29.56 MiB)**. SHA-256:
`44A8013F714B088B3C657B6922193318C8AC4C0890AF9CC2895C4CD818C81EC8`.

The final publish log contains no compiler warnings, trim warnings, NuGet advisories or errors. An earlier publish
in this pass repeated the known `NU1903` high-severity advisory for `Microsoft.DotNet.ILCompiler` 10.0.13
(`GHSA-p3jp-9v83-76w9`), restored by the SDK for the temporary project used to run `scripts/pack-runtime.cs`.
That packaging-tool advisory remains open; the release does not add or change a package dependency.

The exact published file was copied over the isolated desktop app's executable, with matching SHA-256 hashes, and
launched successfully. It reopened the saved session through History, rendered the animated keyed overlay at
1 second correctly, and passed the repaired native System-menu minimize/restore check.

## Not covered here

This was a Windows-only, targeted compatibility pass, not an exhaustive drive through every editor feature added
since 1.5.1. Linux desktop interaction and `scripts/publish.sh` were not exercised on Linux (the Linux project did
compile in the solution build). ComfyUI/GPU generation, second-monitor input, and the other live tests that need
external programs or fixtures were not run. The default suites' 57 skips are the opt-in tests without
those fixtures or credentials.
