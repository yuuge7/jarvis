# Jarvis

[![Release](../../actions/workflows/release.yml/badge.svg)](../../actions/workflows/release.yml)

Instant replay for the whole PC. Jarvis keeps the last moments of your screen in memory. When something happens,
press **Alt+F10**, or just say so, and they are saved as an MP4. It works on the desktop, in windowed games and in fullscreen games.

![The Jarvis window: the replay strip on top, saved clips below it, voice commands on the right](docs/jarvis.png)

- **Instant replay** of the last 15 seconds to 20 minutes, with a second shortcut for a short clip
- **Voice commands** with phrases you choose, such as "Jarvis clip that", in any language
- **Recordings and screenshots**, each with its own shortcut
- **PC sound and microphone**, with push to talk and optional separate tracks for editing
- **Webcam overlay** in any corner
- **Clip library** sorted by game: trim, rename, and make a copy small enough for a chat
- **Updates itself** from the releases on this page, once you say yes
- **Private:** your clips, sound and settings never leave your PC. Jarvis goes online only to ask GitHub for a newer
  version, and you can turn that off

## Install

Needs 64-bit Windows 10 (version 1809 or later) or Windows 11.

1. Download `Jarvis.exe` from the [latest release](../../releases/latest).
2. Put it in a folder where it can stay, and run it. There is no installer, and nothing else to install.

Windows may say it protected your PC, because the program is signed with the project's own certificate and not with one
bought from a certificate authority. Choose **More info**, then **Run anyway**. To check first that the file is genuine,
run this in PowerShell and compare the result with the thumbprint below:

```powershell
(Get-AuthenticodeSignature .\Jarvis.exe).SignerCertificate.Thumbprint
```

```text
80449DB9D35003F2DF2C385271C3AE5146F35A7C
```

### Updates

Jarvis asks GitHub when it starts, and then once a day, whether there is a newer release. If there is one, a message says
so once, and the window shows **Update** and **What's new**. Update downloads the new version, checks it and restarts
Jarvis with it. Nothing is installed without you. Settings and clips are kept.

A download is installed only if it is signed with this project's key and really is the version it claims to be. The
request to GitHub contains nothing about you or your PC, though GitHub sees your internet address, as with any website.
To turn it off, open the **App** settings and switch off **Look for updates**. **Check now** still works then.

Updating by hand works too: quit Jarvis from its icon next to the clock and replace the file. Do this if Jarvis is in a
folder where it isn't allowed to write, such as `C:\Program Files`.

## Use

| Shortcut | What it does |
| --- | --- |
| Alt+F10 | Saves the last minute, or the length you choose |
| Ctrl+Alt+F11 | Saves a short clip, the last 15 seconds unless you change it |
| Alt+F9 | Starts or stops a recording |
| Alt+F1 | Takes a screenshot |
| Alt+Shift+F10 | Turns instant replay on or off |
| Alt+F8 | Turns the microphone on or off |
| Alt+Z | Opens or closes the Jarvis window |

If another app, usually NVIDIA's overlay, already owns a shortcut on first start, Jarvis picks a free one such as
Ctrl+Alt+F10. The window always shows the current shortcuts. Click one there to change it, or press Backspace to
remove it.

Closing the window leaves Jarvis running next to the clock. Clips go to `Videos\Jarvis`, in one folder per game unless
you switch that off.

### Voice commands

Jarvis can save a clip, save a short clip, start and stop a recording, and take a screenshot when you say so. You decide
what to say for each.

1. Turn on **Voice commands** in the settings and click **Teach** next to a command.
2. Check that the right microphone is chosen, and type your phrase. The text is only a reminder.
3. Say the phrase three times, the way you would while playing. Then say it once more to try it, and save.

Jarvis learns how the phrase sounds when you say it, not how it is spelled. Any name, word or accent works, but somebody
else has to teach their own phrases, and a different microphone may need new ones. Two to four words work best. Short
words come up in ordinary talk too often, and phrases that sound alike get mixed up.

If Jarvis misses you, teach the phrase again in the place where you use it, or set **How closely it must match** to
Loose. If it reacts when it shouldn't, choose Strict. Voices from your speakers reach the microphone too, so headphones
help.

### Share a clip

Point at a clip, open the ••• menu and choose **Make a small copy**. Jarvis makes a version that fits in 10, 25 or
50 MB, mixes the sound tracks into one, and puts it on the clipboard, ready to paste into a chat. Long or busy clips get
a lower resolution to fit. The original stays as it is.

### Settings

The settings have five pages: Capture, Sound, Voice, Files and App.

- **Only in fullscreen games:** instant replay then captures nothing on the desktop. It starts within a couple of
  seconds of a game or app going fullscreen and stops a minute after you leave it. Fullscreen video counts too.
  Recordings you start yourself work anywhere.
- **Start over after saving:** the next clip begins where the last one ended, or up to a second before that.
- **Video:** quality or an exact bit rate, H.264 or HEVC, resolution, 30, 60 or 120 fps, which display, and whether the
  mouse pointer shows.
- **Sound:** PC sound and microphone volume with boost, push to talk, and separate audio tracks.
- **Voice:** voice commands, their phrases, and how closely they must match.
- **Webcam:** draws your camera into a corner of clips and recordings, in three sizes, mirrored if you like.
- **Files:** the clips folder, with or without a folder per game, and a size limit. At the limit Jarvis stops saving and
  tells you, and a running recording ends there too. It never deletes clips on its own.
- **New clips:** copy each one to the clipboard right away, stop recordings by themselves after a set time, and save
  screenshots as PNG or JPEG.
- **On screen:** messages, their corner, how long they stay, their sound and its volume, and an optional status badge.
  None of them show up in clips.
- **Colours:** light, dark, or the same as Windows.

### Good to know

- Jarvis records one display with everything on it. Notifications and private windows there end up in clips.
- The microphone and the webcam are off until you turn them on. While voice commands are on and a phrase is taught, the
  microphone listens the whole time. What it hears is compared on your PC and thrown away. Jarvis keeps only numbers that
  describe the sound of your phrases. Your voice ends up in clips only if **Microphone** is on as well.
- With the webcam on, the camera and its light stay on
  while instant replay or a recording runs. Screenshots never include it.
- Clips you delete go to the Recycle Bin. Network drives have none, so there Windows asks before a clip is gone for good.
- Trimming does not re-encode, so quality is untouched, but the result can begin up to a second early.
- Protected video, such as Netflix in some browsers, records as black.
- With HDR on, colours in clips can look washed out or too bright. Clips are always SDR.
- HEVC clips look better at the same size, but Windows needs the HEVC Video Extensions from its Store to play them, and
  Jarvis needs those too to make small copies. If the GPU has no HEVC encoder, Jarvis uses H.264.
- With separate audio tracks on, most players only play the first one, the PC sound. Video editors show both.
- On PCs with two GPUs, Jarvis runs on the one your recorded display is wired to. It sets this for itself under
  Settings > System > Display > Graphics, and restarts itself if you switch to a display on the other GPU.
- Longer clips and higher quality use more memory. The settings show how much. To use as little of the PC as possible,
  turn on **Only in fullscreen games**, choose 30 fps and keep clips short.
- Settings are in `%APPDATA%\Jarvis`, the log is in `%LOCALAPPDATA%\Jarvis`.

## Development

Jarvis is a WPF app in C#. It captures with DXGI desktop duplication and WASAPI, and encodes on the GPU through Media
Foundation. Voice commands use a small sound model that runs on the processor with ONNX Runtime.

### Set up a machine

You need 64-bit Windows 10 or 11, [Git](https://git-scm.com/download/win) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Any editor works. Visual Studio needs a version that
supports .NET 10, with the ".NET desktop development" workload.

```powershell
winget install Git.Git Microsoft.DotNet.SDK.10
```

Open a new terminal, use the green **Code** button on this page to copy the repository's address, then:

```powershell
git clone <address> jarvis
cd jarvis
dotnet run --project src\Jarvis
```

The first build downloads the packages. Quit any installed Jarvis before that, because only one runs at a time: a
second start just opens the window of the first. Development builds share its settings and show `1.0-dev` as their
version. They look for updates in the repository that the git remote `origin` points to, and leave installing to you.

You do not need the signing key to work on Jarvis.

### Check a change

```powershell
dotnet run --project tests\Jarvis.Checks -- unit
```

These checks also run on every pull request. They need no GPU or camera, so they cannot judge capture itself. For
changes to capture, encoding or sound, run the parts that write real clips, and let FFmpeg's decoder inspect the result.
That needs [Python](https://www.python.org/downloads/windows/):

```powershell
pip install av numpy
dotnet run --project tests\Jarvis.Checks -- encode C:\Temp\clips 0 1920 1080 60
python tests\verify.py pattern (Get-ChildItem C:\Temp\clips\*.mp4).FullName
```

`looks` draws every page of the settings, light and dark, into a folder. Look at the pictures after changing the window.

The top of [Program.cs](tests/Jarvis.Checks/Program.cs) and of [verify.py](tests/verify.py) list the other checks. Some
of them record your screen, sound or camera into the folder you name.

### Build the program

```powershell
.\publish.cmd
```

This makes `dist\Jarvis.exe`, a single file that runs on PCs without .NET. It is signed only if the signing key is in
the project folder.

### Find your way around

| Path | What is there |
| --- | --- |
| `src/Jarvis/Engine` | Capture, encoding, the replay memory, writing, trimming and shrinking clips |
| `src/Jarvis/Services` | Shortcuts, tray icon, clip library, game detection, GPU choice, updates, colours, log |
| `src/Jarvis/Recorder.cs` | Connects the engine to settings, shortcuts and messages |
| `src/Jarvis/*.xaml` | The windows |
| `src/Jarvis/Assets` | The icon, the sound model and the public half of the signing key |
| `tests` | The checks |
| `.github/workflows/release.yml` | Pull request checks and releases |

### Contribute

1. Make a branch and commit your change. The first line of each commit message goes into the changelog, so write it for
   the people who use Jarvis.
2. Start that line with `feat:` for something new or `fix:` for a repair, for example
   `fix: keep the microphone on after sleep`. Everything else is listed under "Changed".
3. Run the checks and open a pull request to `main`.

## Releases

Releases are made by [a workflow](.github/workflows/release.yml), not by hand.

| What happens | Result |
| --- | --- |
| A push to `main`, including a merged pull request | A new release, "Jarvis vX.Y" |
| A new pull request from a branch of this repository | A pre-release, "Jarvis vX.Y", to try before merging |
| More commits on a pull request, or one from a fork | Checks only |

Releases of `main` are made one after the other. If you push again while one is being made, the pushes that wait go out
together as one release.

Each release gets the next free number after the newest tag: v1.0, v1.1, and so on, with v1.10 after v1.9. A number is
never used twice, so no release replaces another. The number is stamped into the program during the build and is not
committed. To go to 2.0, raise `VersionPrefix` in [Jarvis.csproj](src/Jarvis/Jarvis.csproj).

Every release has a changelog made from the commit messages since the last full release, also attached as
`CHANGELOG.md`.

### How updates reach people

Running copies of Jarvis read the newest full release of the repository they were built from. For that to work:

- The repository has to be **public**. GitHub hides the releases of a private one, and Jarvis then finds nothing.
- The copy has to come from a release, or be built in a clone of the repository. The address is stamped in during the
  build.

Each release carries `Jarvis.exe.sig`, a signature of the program that Jarvis checks before it installs anything.
Pre-releases are not offered as updates.

### Signing key

Every release is signed with the same key, so people can tell that a new version comes from the same author. The key is
two files in the project folder of whoever maintains Jarvis. Git ignores both:

- `jarvis-signing.pfx`, the certificate with its private key
- `jarvis-signing.password.txt`, its password

> [!WARNING]
> Anyone who has both files can sign programs as Jarvis. Never commit them or send them in a chat. If they are lost,
> they cannot be made again, and the copies people have will refuse every later update. Keep a copy in a password manager or
> on an offline drive.

**On another machine:** copy both files into the project folder there, next to `publish.cmd`. Nothing needs to be
installed in Windows. `publish.cmd` then prints the certificate it signed with, which must be the thumbprint under
[Install](#install).

**On GitHub:** the workflow reads the key from two repository secrets. Set them once, before the first push to `main`,
with the [GitHub CLI](https://cli.github.com/) in the project folder:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("$PWD\jarvis-signing.pfx")) | gh secret set SIGNING_KEY
(Get-Content jarvis-signing.password.txt -Raw).Trim() | gh secret set SIGNING_PASSWORD
```

GitHub never shows a secret again after it is saved, so it does not replace your own copy.

**In a fork:** your fork needs its own key. This makes one and tells the program to trust it:

```powershell
powershell -ExecutionPolicy Bypass -File sign.ps1 -UseMyKey
```

Commit the changed `src/Jarvis/Assets/signing-key.cer`, put your own thumbprint into this file, and set the two secrets.
Never do this in the original project: copies that people already have would refuse every later update.

## Credits

Jarvis uses Google's speech embedding model, ONNX Runtime, NAudio and Vortice.Windows. Their licences are in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
