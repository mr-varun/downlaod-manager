# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

**Saathi** (called VDM, Varsha Download Manager, up to 1.2.0) is an IDM-style download manager for Windows that is growing into a personal hub: a C# / .NET 8 WPF app plus a Manifest V3 extension for Chrome, Edge and Brave.

People see "Saathi" (`AppInfo.Name`). Everything that installed copies look up keeps the name VDM: exe names, `%LOCALAPPDATA%\VDM`, the autostart entry (`AppInfo.InternalName`), the pipe, `com.varun.vdm`, and `Vdm.*` in the code. "VDM" below means the same program.

## Folders

- The source is in this folder (moved up from `download-manager-cs/` on 2026-12-25); all commands below run from here.
- `README.md`: the GitHub front page, with the full feature list and install steps. `build.ps1` copies it into the release.
- `VDM-windows-x64/`: a built release (exes, plus copies of `extension/`, the install scripts and the README). Don't edit it; `scripts\build.ps1` makes the same set of files in `publish\VDM`.
- `VDM-windows-x64.zip`: the zipped release, ready for GitHub Releases (git-ignored). Check its version before publishing: it is not remade by `build.ps1`.

Git root is this folder (branch `main`, **public** GitHub `mr-varun/downlaod-manager`; push only when Varun says so). `VDM-windows-x64*/` and the zip are git-ignored.

## Commands

This PC has the .NET 6 and 10 SDKs and the .NET 8 runtime, so building and testing work as is:

```bash
dotnet build Vdm.sln
dotnet test tests/Vdm.Core.Tests
dotnet test tests/Vdm.Core.Tests --filter "FullyQualifiedName~PauseAndResume"   # one test
node --test tests/extension                                 # the extension's catch rule (common.js)
```

On a PC without the .NET 8 runtime the tests abort with "missing framework": set `DOTNET_ROLL_FORWARD=Major` first.

Release build (self-contained single-file exes in `publish\VDM`):

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

`build.ps1` runs the tests first (it sets roll-forward itself) and stops before touching `publish\VDM` if they fail. Keep an `Assert-LastExit` after every `dotnet` call in it: PowerShell does not stop on a failed program by itself.

## Tools (Dev Pad, mouse + keyboard, projects, voice)

`ToolCatalog` in `Vdm.Core/Tools.cs` lists them; `Ready: false` shows a tool as "coming soon" and keeps it off whatever the settings file says (`AppSettings.IsToolOn`). The sidebar lists them under the downloads, and `ToolPage` takes the place of the download list. Every tool is off by default. The phone side is a web page served by the app (no APK), over any network both are on, at the fixed link `https://<pc name>.local:<port>`. The user's own apps, links and keys stay in the data folder, never in this public repository.

- **Core** (`src/Vdm.Core/Phone`, tested): `PadLayout` (pages and keys, `devpad.json`), `PhonePairing` (one phone; one-time code + approval on the PC, only the key's hash is stored), `PhoneCertificate` (own root + server certificate; the root's key is never kept), `PhoneServer` (own small HTTPS + WebSocket server), `web/` (the phone page, embedded).
- **App** (`src/Vdm.App/DevPad`): `PhoneLink` runs it all (state, retry, `phone.json`), `FirewallRule`, `KeyLauncher`, `ShellIcons`, `InputSender`, `GKeys` (G1-G6 as Ctrl+Alt+Shift+1-6), `PhoneCard` (connection card on both tool pages), and the windows.
- The server listens on all addresses, so it keeps working when the network changes; the firewall rule (local subnet only), HTTPS and pairing protect it. Plain HTTP on the same port gives only the start page (`web/start.*`) and the root certificate: never serve or accept anything else there. Windows itself answers for `<pc name>.local` (mDNS).
- For Dev Pad the phone sends a key **id**, never a path or command; anything it sends before pairing must do nothing.
- Never start listening before `FirewallRule.IsAllowed()`: Windows would show its own question and may add a block rule.
- **Key kinds** (`PadKinds`): `KeyRunner` does them all; `KeyLauncher` only opens, finds and closes windows. A new kind needs `PadKinds.IsValid`, `KeyRunner`, `DevPadPage.Editor` + the Add key menu, and `PadLooks.Emoji`.
- **PC page** (`web/pc.js`): the phone may only do what `PcActions.OnPcPage` allows without a key. Anything that can lose work (sleep, restart, shut down) must be a key the user added, with `Ask: true`. Numbers are sent only while the page is shown (`watch`).
- Port 47800; a test copy (`VDM_TEST_DIR`) uses 47801 and its own firewall rule for the Debug exe path.
- A new certificate (other PC name, or about to run out) means the phone must be set up again, so it also forgets the phone.
- The page is HTTPS, so Safari allows it the microphone and a wake lock. The first version used the PC's own Wi-Fi (Wi-Fi Direct) over HTTP; it is in the git history (`DirectWifi.cs`, up to `3789f69`).
- **Mouse + keyboard:** `web/input.js` (gestures, keys, live typing by comparing the hidden box before and after) → `PhoneInput.Read` (checks every message; a wrong one ends the connection) → `InputSender` (SendInput). Messages are handled in order, so `IPhoneHost.Input` must stay quick. Moves go through `Smoother`, one step per screen picture, because the Wi-Fi sometimes delivers several at once.
- Whatever the phone holds down (buttons, Ctrl, Alt, Shift, Win) must be let go when it disconnects: `InputSender.ReleaseAll`.
- A key name used in `input.js` must exist in `PhoneKeys` (a test compares them).
- The link runs while any phone tool is on; `PhoneLink.IsOn` decides what the phone sees and may use.

## Projects tool

`ProjectsPage` + `ProjectDetails` (App/Projects) show what `Vdm.Core/Projects` reads; `ProjectService` runs one check at a time and lives as long as the app. The list is `projects.json` in the data folder (a list of the user's own projects: never in this repository).

- Reading must never change a project: `Git.RunAsync` sets `GIT_OPTIONAL_LOCKS=0`, turns off gc, fsmonitor and `origin/HEAD` notes; the test `LookingWritesNothingInTheProject` guards it. A look never opens a sign-in window; only a push may.
- Everything that changes something is in `ProjectActions` (commit, push), and only a button calls it. Never add `--force` or `--no-verify`. The push names its branch itself, so the user's `push.default` can't send more.
- "Not found on GitHub" wins over "pushed": old remote refs still look pushed after the repository was deleted. Without internet the last answer stays (`Offline`).
- Unpushed commits of other branches are only a grey note (`OtherBranch`), not work to do.
- `ProjectList.Apply` drops a project only when its place could be read: an unplugged drive must not empty the list.
- Labels in list rows must be able to shrink (`Pill`): one that can't makes all rows wider than the list.
- The tests need `git` on PATH and work on real projects in the temp folder.

## Architecture

The app was called "Varun Download Manager" until 2026-12-20. The internal names `com.varun.vdm` (native host) and the mutex in `Program.cs` keep the old name on purpose, so installed copies and the extension keep working.

Three programs share `Vdm.Core`:

```
extension/background.js
  -> Chrome native messaging (stdin/stdout, 4-byte length + JSON), host name com.varun.vdm
VDM.NativeHost.exe          starts VDM.exe --background if it isn't running (except for "ping")
  -> named pipe VDM-<username>, one JSON line each way (Ipc.cs)
VDM.exe: AppHost.HandleRequestAsync -> DownloadManager -> DownloadEngine
```

- **Vdm.Core** has no UI or Windows-only code; the tests cover only this project.
  - `DownloadManager` owns the list, the queue (`Pump`), speed sampling and saving `downloads.json`.
  - `DownloadEngine.Hls.cs` + `HlsPlaylist` download HLS streams: a window of pieces in parallel, written in order; `Segments[0].Downloaded` and `MediaPartsDone` mark the last whole piece for resume.
  - `VideoSites` runs yt-dlp for video pages (`Kind = "site"`), in a hidden `.vdm-<id>` folder; `MediaTools` downloads yt-dlp, ffmpeg and Deno into `%LOCALAPPDATA%\VDM\tools`. Tests replace yt-dlp through `IToolRunner`.
  - `DownloadEngine` runs one download: probe with `Range: bytes=0-0`, split into segments, write each part at its offset in a `.vdmpart` file, then move it to a unique final name.
- **Vdm.App** is WPF written in C# only, with no XAML. Shared colours, icons, flat rounded buttons (`FlatButton`, built from code templates) and the list columns are in `Ui.cs`; inside the `Ui` class `Border` is a colour, so the control is written `System.Windows.Controls.Border`. `AppHost` owns everything that lives as long as the app (manager, tray, pipe server, clipboard). WinForms is used only for the tray icon and folder picker.
- **Vdm.NativeHost** is published trimmed, so its JSON must go through the source-generated `IpcJsonContext`, not reflection.

### Rules the code depends on

- **Segments:** read or change them under `item.SyncRoot`. `TrySplit` shortens the `End` of a part that is still downloading, which is safe only because the minimum part size is at least two buffers (`MinSegmentBytes`).
- **Resume:** it continues only if the server still reports the same size, range support and version (strong ETag, else Last-Modified); otherwise the download starts from byte 0. Downloads that were running or queued when the app closed load as Paused.
- **Damaged list:** if `downloads.json` can't be read, it is renamed to `downloads.json.damaged-<time>` before anything is saved over it.
- **Errors:** `FatalDownloadException` (404, 403...) is never retried. Network errors, timeouts, 408, 425, 429 and 5xx are retried with back-off.
- **Threads:** engine code changes `DownloadItem` on background threads; `DownloadItem.NotifyContext` posts the property changes to the UI thread. `DownloadManager` events are not posted, so UI handlers must use the Dispatcher.
- **Locks:** cancel a download outside `DownloadManager._gate`, because cancelling can run its clean-up code on the same thread.
- **Browser hand-over:** the extension cancels the browser's download only after VDM answers `ok`. For `source: "browser"`, VDM first checks that it can get the file without the browser's cookies (an HTML page or a fatal error means "no"), so downloads that need a sign-in stay in the browser.

- **Videos:** `DownloadManager.KindFor(url)` decides file / hls / site. Downloads caught by the browser pass `MediaKinds.File`, so a real file never goes to yt-dlp. DRM (SAMPLE-AES, `has_drm`) is refused, never worked around. YouTube is inspected without cookies first.
- **Finished files:** move them with `FileNameHelper.MoveToUnique`; checking the name and moving separately loses a race when two downloads end together.
- **Video button (`extension/video.js`):** only a trusted click may send anything; web pages must not be able to trigger VDM.

### Things to change together

| Change | Places |
|---|---|
| Version | `AppInfo.Version` in `Ipc.cs`, `Vdm.App.csproj`, `app.manifest`, `extension/manifest.json` |
| Extension ID (comes from `key` in `manifest.json`) | `ExtensionInfo.cs`, `scripts/install.ps1`, README |
| Native host name or browser registry keys | `AppInfo` in `Ipc.cs`, `WindowsIntegration.cs`, `extension/common.js`, `install.ps1`, `uninstall.ps1` |
| Default file types to catch | `AppSettings.CaptureExtensions`, `VDM_DEFAULTS` in `extension/common.js` (the app's list replaces it after the first successful message) |
| New extension message field | `IpcRequest` too: the native host re-serializes messages, so unknown fields are dropped |
| Known video sites | `KnownVideoHosts` in `VideoSites.cs`, `VDM_VIDEO_HOSTS` in `extension/common.js` |
| New tool | `ToolCatalog` (`OnPhone` only when `web/` has a part for it), `Ui.ToolGlyph`, `Ui.ToolBrush`, `MainWindow` (its page), README |
| New setting | `AppSettings`, and `SettingsWindow.Save()`, which builds a new `AppSettings`: a property missing there goes back to its default on every save |

### Running a dev build

Set `VDM_TEST_DIR` to a folder to run a test copy next to the installed one: own data, tools, mutex, pipe and phone port, and no registry changes. `VDM.NativeHost.exe` started with the same variable talks to that copy. Without it:

A dev build uses the same data as the installed copy: `%LOCALAPPDATA%\VDM` (`settings.json`, `downloads.json`, `error.log`). Only one copy can run, so if VDM is already in the tray, a new one passes its link over and exits. On start the app also rewrites the "start with Windows" registry entry from the settings, and, if `VDM.NativeHost.exe` is next to it, points the browsers' native host to its own folder.
