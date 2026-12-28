# OCP – Office Control Panel

**English** · [Türkçe](README.tr.md)

A small panel in the Windows 10/11 system tray. It controls the mouse, keyboard, displays, sound and shortcuts from one place, shows how the computer and the network are doing, flies the video in your browser in a window of its own, and exchanges messages with computers on the same network. A single `.exe`, nothing else to install.

<p>
  <img src="docs/panel-dark-en.png" width="49%" alt="The OCP panel in the dark theme: mouse, keyboard, flying video and system; display, sound, network and shortcuts">
  <img src="docs/panel-light-en.png" width="49%" alt="The same panel in the light theme">
</p>

## Install

Open PowerShell, paste this and press Enter:

```powershell
irm https://hssn2.github.io/OCP/install.ps1 | iex
```

No administrator rights needed. OCP is installed in `%LOCALAPPDATA%\Programs\OCP` and starts with Windows.

**Updates:** OCP looks at GitHub once a day. When there is a new version it shows a notification and a bar at the top of the panel; press **Update now** and it downloads the version and restarts itself. It downloads nothing before that. The refresh icon at the top of the panel checks right away.

**Uninstall:**

```powershell
Get-Process OCP -ErrorAction SilentlyContinue | Stop-Process -PassThru | Wait-Process
Remove-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run -Name OCP
Remove-Item "$env:LOCALAPPDATA\Programs\OCP", HKCU:\Software\OCP -Recurse
if ([Security.Cryptography.CngKey]::Exists('OCP chat')) { [Security.Cryptography.CngKey]::Open('OCP chat').Delete() }
```

## What it does

- **Mouse (any brand):** the name of the connected mouse, pointer speed and acceleration, lines per scroll, double-click time
- **DPI:** Razer over Bluetooth (battery too), and SteelSeries Rival 5, Aerox 3/5/9 Wireless, Aerox 5 and Prime Wireless by cable; Logitech office mice such as the MX Master (receiver, Bluetooth or cable, battery too)
- **Keyboard (any brand):** the name of the connected keyboard, repeat speed and delay, battery over Bluetooth
- **Shortcuts:** bind an action to a key combination or to the middle, back or forward mouse button
- **Display:** brightness of each screen, duplicate/extend (the Win+P choices), Windows Night light and its strength
- **Sound:** output device (speakers, headphones, HDMI TV), volume, microphone; optionally the input device and the volume of each app
- **System:** processor, memory, graphics card, disk and network use with a graph of the last minute; free space on each drive
- **Network:** graphs of download and upload speed, total data, local IP; internet IP when you click the eye icon
- **Flying video:** takes the video playing in your browser into a small frameless window above all others; size, corner, opacity
- **Messages:** chat and file transfer with computers on the same network; off at first, explained below

The panel and Windows stay in step: a change made here is applied to Windows, and a change made in Windows shows up in the open panel. Colours follow the Windows theme and accent colour, or choose light, dark or a theme of your own.

### Arranging the panel

The gear icon at the top of the panel opens the editing window. Every change shows in the panel at once.

- Drag modules to reorder them or move them to another column, turn them on or off
- Drag a module by its corner or edge to make it wider or narrower. The panel can have 2, 3 or 4 columns, and a module takes anything from one column to the full width (Shortcuts and Messages at least 2)
- Pull the corner of System, Network or Messages down for taller graphs and a longer chat; the height of the other modules follows their content
- With the keyboard: **Ctrl + arrow keys** move, **Ctrl + Shift + arrow keys** resize
- Theme: the one of Windows, light, dark, or your own background, boxes, text and accent
- Language: English, Spanish, Chinese, German, Russian, Turkish. OCP restarts when you pick one
- Choose the colour of each module and what it shows (hide the DPI setting, for example)
- Pin System, Network and Messages to the desktop, draw graphs as lines or bars. A module on the desktop stays below other windows and is moved by dragging it

Lines per scroll, double-click time, acceleration, night light strength, input device and app volumes are hidden at first; turn them on here.

<p>
  <img src="docs/settings-dark-en.png" width="49%" alt="The editing window in the dark theme: modules, theme and language on the left, the layout in the middle, colour, width and contents of the selected module on the right">
  <img src="docs/settings-light-en.png" width="49%" alt="The same window in the light theme">
</p>

### Flying video

Start the video in the browser and click **Fly the video** in the panel. The same button returns it to its page. Drag the window to move it; resize it by its edge or from the panel. The panel goes up to the whole screen, by its edge the browser allows at most 80%. A corner button puts the video in that corner, and you can still move it by hand afterwards. OCP remembers the size, place and opacity the video had when you returned it. With **Assign a shortcut** it works without opening the panel.

- Works in Chromium browsers such as Chrome, Edge and Helium without an extension: OCP opens the browser's own mini player. Firefox is not supported.
- When you start flying, the browser window must not be minimised and the media button must be on its toolbar (put it back if you removed it). If you return the video while the browser is minimised, it pauses.
- If several videos are playing, the first one in the browser's media list flies.

### Messages and files on the local network

Both computers need OCP. No server, account or internet connection is needed.

1. On both computers, turn on the **Messages** module behind the gear icon. Allow it if Windows Firewall asks.
2. Click **Add a computer** on both, then click the name of the other one on one of them.
3. Both screens show the same code. If it matches, choose **Yes, the same** on both. This is done only once.

<img src="docs/chat-en.png" width="600" alt="The pairing code in the dark theme on the left, a chat with a sent file in the light theme on the right">

- Messages and files go directly from one computer to the other, encrypted (TLS 1.2). A computer that is neither paired with yours nor in a group with it cannot write to you or send you files.
- **Create a group** makes a group of computers you are paired with (20 at most, all with OCP 1.3 or later). The computer that made the group introduces the members to each other. They need not be paired among themselves, but can then write to each other only in that group. Its owner adds and removes members, anybody can leave, and when the owner closes the group it ends for everybody.
- There is no server: a message to the group goes to each member separately, and as long as somebody has not received it, it says "2/3 delivered" below. Every member accepts a file on their own.
- You are asked about every file; without an answer within 2 minutes it is not accepted. Files are saved in `Downloads\OCP`, and an existing file is never overwritten.
- The chat is not saved to disk and is gone when OCP closes. A message written while the other computer is off waits for as long as OCP stays open on yours, and is sent in order once that computer is on the network. Files do not wait.
- The name of your computer is announced on the network only while **Add a computer** is open (2 minutes at most). While the Messages module is on, the ID number of OCP is announced every 5 seconds, which is how paired computers find each other even when their IP changes. The last known address is also asked directly, because some networks do not pass announcements on. If a paired computer still cannot be found, the addresses nearby (1022 at most) are asked one by one at start, when your IP changes, and once an hour. If another computer has taken over the old IP, its ID does not match and nothing is sent to it.
- Somebody listening on the network (with Wireshark, for example) cannot read your messages or files. They do see which two computers exchange data, when, and roughly how much.

**If they do not see each other:** both must be on the same network (guest Wi-Fi and some office networks keep computers apart). While **Add a computer** is open you can also enter the local IP of the other one, which works for paired computers that have lost each other too. If the firewall has no rule, run this in an administrator PowerShell:

```powershell
New-NetFirewallRule -DisplayName OCP -Direction Inbound -Action Allow -RemoteAddress LocalSubnet -Program "$env:LOCALAPPDATA\Programs\OCP\OCP.exe"
```

For administrators who open ports by hand: UDP and TCP 47815.

### What a shortcut can do

| Target | When pressed |
|---|---|
| Site, program, folder | Opens |
| Video, document, other files | Opens in its default program |
| PowerShell script (`.ps1`) | Runs in its own folder, its window closes when done |
| `ocp:video` | Flies the playing video, the same key returns it |
| Sound (`mp3`, `wav`, `m4a`, `aac`, `wma`, `flac`) | Plays without a window, the same key stops it |

Scripts run regardless of the script execution policy of Windows. Bind only files you trust.

## Limits

- DPI needs a separate command for every brand and often every model; the DPI section is hidden for a mouse that is not on the list. Tried on a DeathAdder V2 X HyperSpeed and a SteelSeries Rival 5; the other models were written from documentation.
- **Logitech support has not been tried on a real mouse**, only on a simulated device. Models with a fixed DPI show only their name and battery. Some models report the battery roughly (90, 50, 20, 5). If Logi Options+ is running it can set the DPI back to its own value.
- A SteelSeries mouse does not report its DPI: the panel shows the last value it set. Setting the DPI changes the list behind the DPI button of the mouse to 800, 1600, 2000, 3200 and your value.
- Brightness of an external screen needs DDC/CI turned on in the screen; most TVs do not support it.
- Changes made with the buttons of an external screen or the DPI button of the mouse show up when the panel is opened again.
- Only a server outside can tell your internet IP: OCP asks Cloudflare (`1.1.1.1`) when you click the eye icon, and never before.
- The network total counts from when the adapter was started, so it goes back to zero when the computer restarts.
- Temperatures are not shown, because Windows needs administrator rights and an extra driver for them.
- Windows has no official interface for Night light and for choosing the output device. A large Windows update may break them.
- Flying video finds the browser's buttons through the interface that screen readers use. A browser update may break it.
- Translations other than Turkish have not been checked by native speakers. The install script and `docs/protokoller.md` are in Turkish only.
- `OCP.exe` is not digitally signed. If you download it with a browser, Windows SmartScreen may warn you.

## Development

The .NET Framework compiler that comes with Windows and the Windows 10/11 SDK (`Windows.winmd`) are enough.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1     # makes OCP.exe
powershell -ExecutionPolicy Bypass -File .\test.ps1      # data format tests, changes no settings
powershell -ExecutionPolicy Bypass -File .\install.ps1   # installs the OCP.exe you built
```

| File | Content |
|---|---|
| `OCP.cs` | Razer protocol, Windows mouse settings, panel, tray icon |
| `Mice.cs` | Brands with adjustable DPI, SteelSeries protocol |
| `Logitech.cs` | Logitech protocol (HID++ 2.0) |
| `Keyboard.cs` | Key repeat, finding the connected mouse and keyboard |
| `Shortcuts.cs` | Shortcuts |
| `Screen.cs` | Brightness (DDC/CI and WMI), Night light |
| `Audio.cs` | Volume and output device (Core Audio) |
| `Update.cs` | Version number, updates from GitHub |
| `Video.cs` | Opening and placing the browser's mini player |
| `Modules.cs` | Modules, their order and widths |
| `Panels.cs` | Column layout, rows that fit a narrow module |
| `Theme.cs` | Colours, built-in themes and the user's own |
| `Lang.cs`, `Languages.txt` | Languages |
| `Meters.cs` | System and network readings, graphs |
| `Desktop.cs` | Modules pinned to the desktop |
| `Lan.cs` | Finding, pairing, encrypted messages and files on the local network |
| `Groups.cs` | Groups: introducing the members, group messages |
| `Chat.cs` | Messages module |
| `Settings.cs`, `Settings.xaml` | Editing window |
| `Popup.xaml` | Look of the panel |

**Adding a brand:** derive from the `DpiMouse` class in `Mice.cs` and add it to the `Brands` list; the panel does the rest. Write the commands down in `docs/protokoller.md` too.

**Adding a module:** put a box named `<name>Module` in `Popup.xaml` with parts named `<name>Item<part>` that can be hidden, and add a line to the `Known` list in `Modules.cs`.

**Adding a text:** write it in Turkish inside `Lang.T("…")` in code (as it is in XAML) and add a line with all six languages to `Languages.txt`. `test.ps1` tells you if one is missing.

**Making a release:** raise the version in `Update.cs`, commit, tag it with the same number and push. GitHub Actions does the rest.

```powershell
git tag v1.0.0
git push origin main v1.0.0
```

## License

[MIT](LICENSE). OCP contains no code from other projects and needs none of them to run or build; all mouse commands are written down in [docs/protokoller.md](docs/protokoller.md) (in Turkish).

Thanks to those who first worked out and shared these commands: [OpenSnek](https://github.com/gh123man/OpenSnek) (Razer), [rivalcfg](https://github.com/flozz/rivalcfg) (SteelSeries), [libratbag](https://github.com/libratbag/libratbag) (Logitech).
