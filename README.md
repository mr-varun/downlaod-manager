# Saathi - Personal Hub

Your own download manager for Windows, written in C# (.NET 8, WPF), with a browser extension for
Chrome, Edge and Brave that hands downloads over to it, the way IDM does. More tools are being added to it.

Up to version 1.2.0 it was called VDM (Varsha Download Manager). The program files and folders keep that name
(`VDM.exe`, `%LOCALAPPDATA%\VDM`), so an update finds your downloads and settings.

**Download:** get `VDM-windows-x64.zip` from the Releases page of this repository, then follow
[Install](#install-windows-10-or-11). Windows 10 or 11, 64-bit; nothing else to install.

## Tools

Every tool is off until you turn it on.

| Tool | What it does |
|---|---|
| Dev Pad | App icons on your phone: tap one and the app opens on the PC |
| Mouse + keyboard | Your phone as a touchpad and keyboard for the PC |
| Projects | Your git projects: what is not committed, not pushed or missing on GitHub, with history, commit and push |
| Voice assistant | Coming soon: spoken commands such as "open the browser" or "pause downloads", offline |

### Dev Pad

Pages of keys for apps, files, folders and websites. An app that is already open comes to the front. There is
no app to install on the phone: it opens a web page from the PC. The link is fixed, `https://<your PC's name>.local:47800`,
and works on every Wi-Fi that the PC and the phone share, at home or at the office, also without internet.

1. Open **Dev Pad**, press **Turn on**, then **Allow** (Windows Firewall, needs an administrator once).
2. Press **Connect iPhone** and scan the code. The first time, the page shows how to trust the PC's certificate
   (a few taps in the iPhone's Settings). Do this at home, not on a public Wi-Fi.
3. Press **Allow** on the PC. On the phone use **Share > Add to Home Screen**.
4. Press **Add key** and choose what the keys open.

A key can be an app, a file, a folder or a website, and also:

| Key | What it does |
|---|---|
| Shortcut keys | Presses a combination such as Ctrl+Shift+P in the window in front |
| Text | Types a saved text |
| Command | Runs a command in a folder, in a command window that stays open |
| PC action | Lock, screen off, sleep, restart, shut down, media, volume, screenshot and more |
| Several keys in one | Opens other keys one after another |

Keys can have their own emoji and colour, and can be dragged into order. On the phone a green line marks the apps that are
open; hold such a key for a new window or to close it. The last page, **PC**, shows volume, processor, memory, battery and
your downloads. Sleep, restart and shut down ask first.

A key can also be opened by a G key (G1 to G6) of your keyboard: click the key, choose **Keyboard key**, and set that
G key to Ctrl+Alt+Shift+1 (to 6) in the keyboard's own program.

### Mouse + keyboard

Uses the same connection and the same page as Dev Pad; the phone shows both when both are on.

- **Touchpad:** slide to move, tap to click, tap twice for a double click, tap and slide to drag. Two fingers scroll,
  a two-finger tap is a right-click, pinch zooms, and three fingers show all windows or the desktop.
- **Keyboard:** the phone's own keyboard types straight into the PC, in any language. Ctrl, Alt, Shift and Win can be
  held for one key or click, or until you let go of them. There are also arrows, F-keys, media and volume keys.
- **Text:** write or dictate a longer text on the phone, then send it to the PC.

It does not work in programs that run as administrator or on the lock screen: Windows blocks that.

### How the phone link is protected

The connection is HTTPS, so others on the same Wi-Fi can't read what you type. The certificate is made on your PC, and
the key that signed it is thrown away at once, so it can't be used to imitate other sites. It lasts a little over two
years; after that, or when the PC gets another name, connect the phone again. Windows Firewall lets in only devices on
the same network. Anyone there can open the start page, but not use it: one phone at a time can be paired, with a
code that works once and your approval on the PC. For Dev Pad the phone only sends which key was tapped, so it can open
nothing that you didn't add. With **Mouse + keyboard** on, the paired phone can do what a real mouse and keyboard can.

Some office and guest networks don't let devices see each other. Then turn on the iPhone's Personal Hotspot and connect
the PC to it: the link stays the same.

### Projects

Needs [Git for Windows](https://git-scm.com/download/win). Press **Turn on** and tick the drives or folders to look in.

| Part | What it does |
|---|---|
| Check projects | Finds new projects and takes removed ones off the list. A drive that can't be read changes nothing |
| Refresh (F5) | Reads every project again and asks GitHub |
| Number tiles, search | Show only the projects you want to see |
| Click a project | Its changed files and its history, with the files of each commit |
| Commit | You tick the files and write a message. Files that may hold passwords, keys or data start without a tick. The project's own checks (pre-commit) always run |
| Push | Shows the commits first. Never forced: if GitHub has newer commits, nothing is sent |

Except for Commit and Push it only looks. It uses the sign-in that Git already has; Saathi doesn't see or save it.

## What it does

- **Fast split downloads:** each file is split into up to 32 parts (16 by default) that download at the
  same time using HTTP Range requests. When a part finishes early, Saathi splits the biggest part that's
  left and puts the free connection on it, so all connections stay busy until the end.
- **Falls back cleanly:** servers that don't allow ranges, or don't send a size, download as one stream.
- **Pause, resume, restart-proof:** pause any download and resume it later, even after closing Saathi or
  restarting the PC. Progress is saved to disk every couple of seconds.
  If the file changed on the server in the meantime, Saathi starts it again instead of mixing old and new parts.
- **Sign-in downloads:** the extension passes the browser's cookies for the link, so files behind a
  sign-in download in Saathi too. Cookies are only kept in memory and only sent to their own site.
- **Videos from web pages:** point at a video and click **Download this video**, or pick one from the
  extension's popup. Choose the quality (up to 4K where the site has it) or sound only (MP3, M4A).
  - Streams (HLS, `.m3u8`): Saathi downloads the pieces in parallel, unlocks standard AES-128 ones and joins them.
  - YouTube and over a thousand other sites: through [yt-dlp](https://github.com/yt-dlp/yt-dlp).
  - Not possible: copy-protected (DRM) videos such as Netflix, and live streams while they run.
- **Fast start:** the first request already downloads the first part; no extra "just asking" request.
- **Retries by itself:** network drops, timeouts and server errors (5xx, 429) are retried with back-off.
  Errors that won't go away (404, 403) stop straight away with a clear message.
- **Queue:** choose how many downloads run at once (3 by default); the rest wait their turn.
- **Speed limit:** one global limit across all downloads, or unlimited.
- **Modern window:** dark sidebar with categories, counts and tools, search box, live speed, coloured file-type
  tiles, slim progress bars. Filter by category (Compressed, Documents, Music, Programs, Video, Images,
  Other), Unfinished or Finished.
- **Details window:** live view of one download with a bar that shows each part filling in.
- **Smart file names:** from the server's Content-Disposition header (including UTF-8 names), then the
  link, made safe for Windows. Existing files are never overwritten: you get "file (1).zip".
- **Category folders:** files can be sorted into Downloads\Video, Downloads\Programs and so on.
- **Organise:** pick any folder and sort its loose files into Video, Documents, Compressed, Images,
  Programs, Music and Other. Nothing is overwritten, unfinished downloads stay, and Undo puts it all back.

### Windows integration

- Tray icon with menu (open, add, pause all, resume all, settings, exit); closing the window keeps Saathi in the tray.
- Notifications when a download finishes or fails (click to show the file in Explorer).
- Download progress on the taskbar button.
- Watches the clipboard: copy a link to a file type you catch and the add window opens.
- Drag a link from the browser onto the window to add it. Ctrl+N or Ctrl+V adds a link too.
- Start with Windows (optional, starts hidden in the tray).
- Keeps the PC awake while downloads run (optional).
- Saves to your real Downloads folder (even if you moved it), opens files and folders in Explorer.
- One copy only: running VDM.exe again, or VDM.exe "https://…", passes the link to the open copy.

### Browser extension (Chrome, Edge, Brave)

- Catches downloads of the file types you choose (zip, exe, mp4, pdf and more), and any other file over
  5 MB (you can change this), and hands them to Saathi,
  with the real file name, size and page address. The browser's own download is cancelled.
- Before taking a download, Saathi checks it can reach the file. If it can't, the download stays in the
  browser, so nothing is lost.
- Shows **Download this video** on videos under the mouse (can be turned off in the popup), counts the
  videos of a page on its icon, and lists them in the popup.
- Right-click a link, video, audio or image: **Download with Saathi**.
- Right-click a page: **Download all file links on this page with Saathi**.
- Toolbar popup: turn catching on or off, let the next download stay in the browser, paste a link,
  open Saathi. The list of file types is taken from Saathi's settings automatically.
- If Saathi is closed, it starts by itself when the extension sends it something.

## Install (Windows 10 or 11)

1. Unzip **VDM-windows-x64.zip** anywhere.
2. Double-click **install.cmd** (no admin needed). It copies Saathi to
   %LOCALAPPDATA%\Programs\VDM, registers the browser bridge for Chrome, Edge and Brave, adds Start menu
   and desktop shortcuts, and opens Saathi. Add `-StartWithWindows` to start with Windows.
3. Add the extension: open `chrome://extensions` (or `edge://extensions`), turn on **Developer mode**,
   click **Load unpacked** and pick %LOCALAPPDATA%\Programs\VDM\extension (the installer opens that folder).
   The extension ID should be `apaoodacfddfjcaabmgkmnfhfmekgikb`.

You can also just run VDM.exe from the unzipped folder: it sets up the browser bridge on every start.
VDM.exe is self-contained, so you don't need to install .NET. Windows SmartScreen may warn the first
time because the app isn't signed: choose **More info > Run anyway**.

To remove it, run `uninstall.ps1` in %LOCALAPPDATA%\Programs\VDM (your downloaded files stay).

## Video tools

YouTube and other video sites need three free programs: yt-dlp (reads the page), ffmpeg (joins picture and
sound) and Deno (runs YouTube's player code). They are not part of Saathi: the first time you need them, Saathi
offers to download them from their official GitHub releases (about 155 MB), checks each against its
published SHA-256 checksum, and keeps them in %LOCALAPPDATA%\VDM\tools. When a site stops working, use
**Settings > Videos > Get or update the video tools**.

YouTube is read without your sign-in first; your cookies are only used when YouTube asks for a sign-in.
Download only videos you have the right to save, and check the site's terms: YouTube's don't allow
downloading unless the site offers it or you have permission.

## Where things are kept

- Settings: %LOCALAPPDATA%\VDM\settings.json
- Download list and resume data: %LOCALAPPDATA%\VDM\downloads.json
- If the download list is ever damaged, Saathi keeps it as downloads.json.damaged-<time> and starts a new one
- Partly downloaded files sit next to the final file as `name.<id>.vdmpart` until they finish
  (videos from sites: in a hidden folder `.vdm-<id>`).
- Projects: the list in `projects.json`, same folder
- Dev Pad: keys in `devpad.json`, the certificate (encrypted) and the paired phone in `phone.json`, same folder
- Problems are logged to %LOCALAPPDATA%\VDM\error.log

## Build from source

Needs the .NET 8 SDK or newer. Run these commands in the repository folder.

```
dotnet test tests/Vdm.Core.Tests           # 103 tests, runs on Windows, Linux or macOS
powershell -ExecutionPolicy Bypass -File scripts\build.ps1   # Windows: builds publish\VDM
```

Manual publish:

```
dotnet publish src/Vdm.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/VDM
dotnet publish src/Vdm.NativeHost -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true -o publish/VDM
```

The WPF app is written in C# only (no XAML), so it also builds on Linux or macOS with `EnableWindowsTargeting`.

## Project layout

| Folder | What's in it |
|---|---|
| src/Vdm.Core | Download engine (split parts, resume, retries, speed limit), queue, saving, file names, browser bridge protocol |
| src/Vdm.App | The Windows app: main window, add window, settings, details, tray, clipboard, Windows integration |
| src/Vdm.NativeHost | Small program Chrome/Edge start to pass messages from the extension to the app |
| extension | Manifest V3 browser extension |
| tests/Vdm.Core.Tests | Tests against a local HTTP server: split download, no-range fallback, pause/resume, resume after restart, retries, queue, speed limit and more |
| scripts | install, uninstall and build scripts |

## How the browser bridge works

The extension talks to `VDM.NativeHost.exe` through Chrome native messaging (host name `com.varun.vdm`,
registered under HKCU for Chrome, Edge and Brave). The host passes each message over a named pipe that
only your Windows user can open, to the running Saathi app, and starts Saathi if it isn't running.

## License

MIT. See the [LICENSE](LICENSE) file. The QR codes are made with [QRCoder](https://github.com/Shane32/QRCoder) (MIT, see
[THIRD-PARTY.md](THIRD-PARTY.md)).
