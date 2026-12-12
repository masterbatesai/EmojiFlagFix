<p align="center">
  <img src="docs/logo.png" width="128" alt="Emoji Flag Fix logo">
</p>

<h1 align="center">Emoji Flag Fix</h1>

<p align="center">
  Country flag emoji for Windows 🇺🇦 🇯🇵 🇧🇷 🇩🇪 🇨🇦<br>
  <a href="https://github.com/masterbatesai/EmojiFlagFix/releases/latest"><b>⬇ Download EmojiFlagFix.exe</b></a><br>
  <sub>Source on <a href="https://github.com/masterbatesai/EmojiFlagFix">GitHub</a> · mirror on <a href="https://gitlab.com/masterbates/EmojiFlagFix">GitLab</a></sub>
</p>

---

Windows' emoji font, **Segoe UI Emoji**, has no country flags. Instead of 🇯🇵 you see two letters
(**JP**). Emoji Flag Fix swaps that font for **[Noto Color Emoji](https://github.com/googlefonts/noto-emoji)**,
Google's open-source emoji font, which has every flag. It's one click, and you can undo it.

<p align="center">
  <img src="docs/before-after.png" width="800" alt="Before: Windows shows flags as letters like UA JP BR. After Emoji Flag Fix: real flag emoji.">
</p>

<p align="center">
  <img src="docs/screenshot.png" width="560" alt="Emoji Flag Fix window">
</p>

## How to use it

1. Download **EmojiFlagFix.exe** from [Releases](https://github.com/masterbatesai/EmojiFlagFix/releases/latest) and put it in a folder you'll keep,
   such as `Documents\EmojiFlagFix`. The app saves a backup of your original font next to itself.
2. Open it, click **Yes** in the admin prompt, then click **Install flag emoji**.
3. **Restart** Windows. Use *Restart*, not *Shut down*, because Fast Startup skips the font swap.
4. **Check it worked:** open the [flag test page](FLAGS.md) in Edge or Chrome. You should see flags, not letters.

To undo, open the app, click **Restore original**, and restart.

It needs nothing else. It runs on Windows 10 and 11 as they come, with no .NET, Python or PowerShell to install.

## Where you'll see flags

Anywhere Windows draws emoji with its own font, for example Chrome and Edge web pages, Notepad,
Windows Terminal and most desktop apps.

Some apps can only read an older, flat kind of colour emoji. Discord's new Windows client (Phoenix) is one.
Since version 1.1.0 the font has both kinds, so emoji show there too, just without gradients and shading.

What doesn't change:

- **File names in Explorer.** Explorer doesn't use Segoe UI Emoji for file names, so flags there still show as letters.
- **Apps that ship their own emoji**, such as Firefox and Discord. They already show flags.
- **Emoji style.** Every app that uses the system emoji font gets Google's emoji style, not Microsoft's.

## "Windows protected your PC" / "Unknown publisher"

The exe isn't code-signed (certificates cost money), so Windows shows these warnings:

- **SmartScreen:** click **More info → Run anyway**.
- **Admin prompt:** it says *Unknown publisher*. The app needs admin rights because it replaces a file in `C:\Windows\Fonts`.

You don't have to trust a random exe:

- The whole source code is in this repository: `src\`, `FontFile.cs` and `build.ps1`.
- Every release lists the SHA-256 of its exe. Check that your download matches it in PowerShell:
  ```powershell
  (Get-FileHash .\EmojiFlagFix.exe -Algorithm SHA256).Hash
  ```
- Or build it yourself (see below). It takes a few seconds and needs nothing but Windows.

## FAQ

**Emoji are blank in Discord's new client or another app.**
Version 1.0.0 had this problem. Get the latest version, click **Update flag emoji** and restart.

**I installed or restored the font, but nothing changed.**
You may have a second font called Segoe UI Emoji. If you ever opened a downloaded emoji font and clicked
*Install*, Windows put it in your own fonts folder, and apps use that copy instead of the system one. The app tells you
when it finds one and offers to remove it. It keeps a copy in `backup\user-fonts\`.

**Flags disappeared after a Windows update.**
Updates and `sfc /scannow` can put Microsoft's font back. Open the app and click **Install flag emoji** again.

**Windows won't start properly, or emoji look broken. How do I undo it without the app?**
In the app, choose **More → Create a Recovery Command Prompt kit** and save it to a USB stick *before* you
need it. Boot into *Settings → System → Recovery → Advanced startup → Troubleshoot → Command Prompt*,
then run `restore.cmd` from the kit. `README.txt` in the kit has the steps.

**Can I use a newer Noto Color Emoji?**
Yes. Download `NotoColorEmoji-Regular.ttf` from [Google Fonts](https://fonts.google.com/noto/specimen/Noto+Color+Emoji),
then use **More → Build from a Noto Color Emoji download** followed by **Install**. The app renames the font and
adds the flat emoji for you.

**Does it work on Windows 10?**
It's tested on Windows 11. Windows 10 should run the app, but whether flags render there hasn't been tested yet.
Reports are welcome in [Issues](https://github.com/masterbatesai/EmojiFlagFix/issues).

**What exactly does Install do?**

1. Checks that the new font is a valid font whose family name is exactly `Segoe UI Emoji`.
2. Copies Microsoft's original `seguiemj.ttf` to `backup\` next to the exe.
3. Puts the new font in `C:\ProgramData\EmojiFlagFix\` with the same read access a stock font has.
4. Takes ownership of `C:\Windows\Fonts\seguiemj.ttf` from TrustedInstaller (`takeown` / `icacls`).
5. Calls `MoveFileEx(…, MOVEFILE_DELAY_UNTIL_REBOOT)`, so Windows swaps the file early in the next boot,
   before anything has the font open.

If there is a second Segoe UI Emoji in a user's fonts folder, it asks first whether to remove that too.

Nothing else on the system changes. **Cancel the scheduled change** removes the request again if you
haven't restarted yet.

## Command-line version

`EmojiFlagFix.ps1` does the same as the app from an admin PowerShell window:

```powershell
.\EmojiFlagFix.ps1 status
.\EmojiFlagFix.ps1 install            # -DryRun shows the steps without changing anything
.\EmojiFlagFix.ps1 restore
.\EmojiFlagFix.ps1 cancel
.\EmojiFlagFix.ps1 removeextra        # removes a second Segoe UI Emoji from your own fonts folder
.\EmojiFlagFix.ps1 build -NotoPath .\NotoColorEmoji-Regular.ttf -Force
.\EmojiFlagFix.ps1 recoverykit -OutDir E:\EmojiFlagFix-Recovery
```

## Building from source

You need Windows and nothing else. It uses the C# compiler that ships with Windows (.NET Framework 4.8):

```powershell
git clone https://github.com/masterbatesai/EmojiFlagFix
cd EmojiFlagFix
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Version 1.1.0
```

| Path | What it is |
|---|---|
| `src/MainForm.cs` | The window |
| `src/Engine.cs` | Install / restore / cancel / build / recovery kit |
| `FontFile.cs` | Small TrueType reader and writer that renames the font |
| `src/FlatColor.cs` | Adds the flat (COLRv0) emoji for apps that can't read the newer format |
| `src/UserFonts.cs` | Finds and removes second copies of Segoe UI Emoji |
| `src/IconArt.cs` | Draws the logo; the build turns it into the icon |
| `noto-segoe.ttf` | Noto Color Emoji with its names changed to Segoe UI Emoji and flat emoji added; built into the exe |
| `EmojiFlagFix.ps1` | Command-line version |

**To make a release:**

1. Build with the new version number: `.\build.ps1 -Version 1.1.0`. It prints the exe's SHA-256.
2. Tag the commit and push the tag: `git tag 1.1.0`, then `git push origin 1.1.0`.
3. On GitHub, open **Releases → Draft a new release**, pick the tag, paste the SHA-256 into the notes and
   attach `EmojiFlagFix.exe`.

## Credits and licenses

- Code: [MIT](LICENSE).
- Font: [Noto Color Emoji](https://github.com/googlefonts/noto-emoji) © Google, [SIL Open Font License 1.1](OFL.txt).
  Changes: the font's name records, and added flat (COLRv0) versions of its emoji. Google's original artwork is unchanged.
- The method (rename Noto Color Emoji to Segoe UI Emoji and swap it in) comes from
  [this guide in r/Windows11](https://www.reddit.com/r/Windows11/s/y5exCuqAqH). That guide was in turn
  inspired by [this r/typography comment](https://www.reddit.com/r/typography/comments/191uwnj/i_need_help_fixing_the_metadata_in_my_font_files/kgz7osm/).
  Thanks to both authors.
- This repository doesn't contain any Microsoft font files. Your own `seguiemj.ttf` stays on your PC.
- This project isn't affiliated with Microsoft or Google. Segoe is a trademark of the Microsoft group of companies.
  Noto is a trademark of Google LLC.

Use it at your own risk. It replaces a Windows system file. The app keeps a backup and has a one-click
restore, but make the recovery kit if you want a way back that doesn't need Windows to start.
