// The work behind the buttons: same steps as EmojiFlagFix.ps1, in C#.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace EmojiFlagFix
{
    public class FontInfo
    {
        public string Path, Sha256, Error, Family, Version, Copyright, Color;
        public long Size;
        public bool Valid, IsSegoe, IsOriginal;
        public bool LacksFlat; // COLRv1 only: blank in apps that can only read COLRv0

        public string Kind
        {
            get
            {
                if (!Valid) return "Unreadable font: " + Error;
                if (IsOriginal) return "Microsoft Segoe UI Emoji " + ShortVersion + " (no flags)";
                if (IsSegoe) return "Replacement emoji font, " + ShortVersion;
                return "Other font: " + Family;
            }
        }

        public string ShortVersion
        {
            get
            {
                string v = Version ?? "";
                int semi = v.IndexOf(';');
                if (semi > 0) v = v.Substring(0, semi);
                return v.Replace("Version ", "v").Trim();
            }
        }

        public static FontInfo Read(string path)
        {
            if (path == null || !File.Exists(path)) return null;
            var i = new FontInfo();
            i.Path = System.IO.Path.GetFullPath(path);
            i.Size = new FileInfo(path).Length;
            i.Sha256 = Engine.HashFile(path);
            try
            {
                var f = SfntFont.Load(i.Path);
                i.Valid = true;
                i.Family = f.FamilyName;
                i.Version = f.GetName(5);
                i.Copyright = f.GetName(0) ?? "";
                var colors = new List<string>();
                foreach (var t in new[] { "COLR", "CBDT", "sbix", "SVG " }) if (f.HasTable(t)) colors.Add(t.Trim());
                i.Color = colors.Count > 0 ? string.Join(", ", colors) : "none";
                i.LacksFlat = FlatColor.Needed(f);
                i.IsSegoe = i.Family == Engine.FamilyWanted;
                i.IsOriginal = i.IsSegoe && i.Copyright.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception ex) { i.Error = ex.Message; }
            return i;
        }
    }

    public enum FontState { FlagsOn, Original, Other, Missing }

    public class Status
    {
        public FontInfo Current, Backup, PendingFont;
        public FontState State;
        public bool Pending, IsBuiltInFont;
        public List<UserFont> Extra = new List<UserFont>(); // per-user copies that hide the system font
    }

    public static class Engine
    {
        public const string FamilyWanted = "Segoe UI Emoji";
        const string PayloadResource = "EmojiFlagFix.noto-segoe.ttf";
        const string SessionKey = @"SYSTEM\CurrentControlSet\Control\Session Manager";
        const string PendingValue = "PendingFileRenameOperations";

        const string SidAdmins = "*S-1-5-32-544", SidSystem = "*S-1-5-18", SidUsers = "*S-1-5-32-545",
                     SidAppPackages = "*S-1-15-2-1", SidRestrictedAP = "*S-1-15-2-2",
                     SidTrustedInst = "*S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

        public static string AppDir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        public static string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        public static string SystemFont { get { return System.IO.Path.Combine(WinDir, @"Fonts\seguiemj.ttf"); } }
        public static string BackupDir { get { return System.IO.Path.Combine(AppDir, "backup"); } }
        public static string OriginalBackup { get { return System.IO.Path.Combine(BackupDir, "seguiemj.original.ttf"); } }
        public static string StageDir { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EmojiFlagFix"); } }
        public static string StagedFile { get { return System.IO.Path.Combine(StageDir, "seguiemj.pending.ttf"); } }
        static string Sys32(string exe) { return System.IO.Path.Combine(Environment.SystemDirectory, exe); }

        public static Action<string> Log = delegate { };

        // ---------------------------------------------------- built-in font --

        public static bool HasBuiltInFont
        {
            get { return Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadResource) != null; }
        }

        static string builtInHash;
        public static string BuiltInHash
        {
            get
            {
                if (builtInHash == null && HasBuiltInFont)
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource))
                    using (var sha = SHA256.Create())
                        builtInHash = Hex(sha.ComputeHash(s));
                return builtInHash;
            }
        }

        public static void ExtractBuiltInFont(string dest)
        {
            if (!HasBuiltInFont) throw new InvalidOperationException("This build has no built-in font. Choose a font file instead.");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource))
            using (var f = File.Create(dest))
                s.CopyTo(f);
        }

        // ------------------------------------------------------------ status --

        public static Status GetStatus()
        {
            var st = new Status();
            st.Current = FontInfo.Read(SystemFont);
            st.Backup = FontInfo.Read(OriginalBackup);
            if (st.Current == null) st.State = FontState.Missing;
            else if (st.Current.IsOriginal) st.State = FontState.Original;
            else if (st.Current.IsSegoe) st.State = FontState.FlagsOn;
            else st.State = FontState.Other;
            st.IsBuiltInFont = st.Current != null && st.Current.Sha256 == BuiltInHash;

            foreach (var op in OurPendingOps())
            {
                st.Pending = true;
                string src = op.Key;
                int q = src.IndexOf(@"\??\", StringComparison.Ordinal);
                if (q >= 0) src = src.Substring(q + 4);
                st.PendingFont = FontInfo.Read(src);
            }
            st.Extra = UserFonts.Find();
            return st;
        }

        // ------------------------------------------------------------ actions --

        public static void Install(string customFont)
        {
            Directory.CreateDirectory(StageDir);
            string incoming = System.IO.Path.Combine(StageDir, "incoming.ttf");
            try
            {
                if (customFont == null) { Log("Unpacking the built-in Noto Color Emoji font"); ExtractBuiltInFont(incoming); }
                else { Log("Using " + customFont); File.Copy(customFont, incoming, true); }

                var info = CheckFont(incoming, "Flag font");
                Log("  " + info.Kind + ", colour: " + info.Color);
                if (!info.IsSegoe)
                    throw new InvalidOperationException("That font is called '" + info.Family + "', not 'Segoe UI Emoji', so Windows would ignore it. Use 'Build from a Noto download' first.");
                if (info.IsOriginal)
                    throw new InvalidOperationException("That is Microsoft's original font. Use Restore instead.");
                if (info.LacksFlat)
                    Log("Note: this font has no COLRv0 emoji, so some apps (such as Discord's Phoenix client) will show blanks. 'Build from a Noto download' adds them.");

                if (SameAsSystem(info)) return;

                Log("Backing up the original Segoe UI Emoji");
                SaveOriginalBackup();
                Schedule(incoming, "flag font");
            }
            finally { TryDelete(incoming); }
        }

        public static void Restore(string customFont)
        {
            string src = customFont ?? OriginalBackup;
            if (!File.Exists(src))
                throw new FileNotFoundException("No backup of the original font at " + src + ". Choose a copy of seguiemj.ttf from any Windows 10/11 PC.");
            Log("Using " + src);
            var info = CheckFont(src, "Original font");
            Log("  " + info.Kind);
            if (!info.IsOriginal)
                throw new InvalidOperationException("That file is not Microsoft's Segoe UI Emoji.");
            if (SameAsSystem(info)) return;
            Schedule(src, "original Segoe UI Emoji");
        }

        // True (and nothing else to do) when the system already has this font.
        static bool SameAsSystem(FontInfo info)
        {
            var cur = FontInfo.Read(SystemFont);
            if (cur == null || cur.Sha256 != info.Sha256) return false;
            if (OurPendingOps().Count > 0)
            {
                Log("Windows already has this font; cancelling the other scheduled change.");
                Cancel();
            }
            else Log("Windows already uses this exact font. Nothing to do.");
            return true;
        }

        public static void RemoveExtra(List<UserFont> fonts)
        {
            foreach (var f in fonts) UserFonts.Remove(f, System.IO.Path.Combine(BackupDir, "user-fonts"), Log);
            Log("Reopen your apps to see the change. If one still shows the old emoji, restart Windows.");
        }

        public static int Cancel()
        {
            int removed = RemoveOurPendingOps();
            TryDelete(StagedFile);
            if (removed > 0)
            {
                Log("Cancelled " + removed + " scheduled change(s)");
                try
                {
                    Run(Sys32("icacls.exe"), SystemFont, "/grant:r", SidAdmins + ":RX", SidSystem + ":RX");
                    Run(Sys32("icacls.exe"), SystemFont, "/setowner", @"NT SERVICE\TrustedInstaller");
                    Log("Gave seguiemj.ttf back to TrustedInstaller");
                }
                catch (Exception ex) { Log("Note: could not reset file ownership (" + ex.Message + ")"); }
            }
            else Log("Nothing was scheduled.");
            return removed;
        }

        public static List<string> Build(string notoPath, string segoePath, string outPath)
        {
            if (segoePath == null)
            {
                var b = FontInfo.Read(OriginalBackup);
                var c = FontInfo.Read(SystemFont);
                if (b != null && b.IsOriginal) segoePath = OriginalBackup;
                else if (c != null && c.IsOriginal) segoePath = SystemFont;
                else throw new InvalidOperationException("Need an original Segoe UI Emoji to copy names from, but none was found in the backup folder or in Windows.");
            }
            Log("Copying names from " + segoePath);
            var noto = SfntFont.Load(notoPath);
            var segoe = SfntFont.Load(segoePath);
            Log("Reading " + notoPath + " (" + noto.FamilyName + ")");
            var log = SfntFont.CopyNames(noto, segoe, "Noto Color Emoji");
            if (log.Count == 0) throw new InvalidOperationException("No name in that font contains 'Noto Color Emoji'. Is it the Noto Color Emoji download?");
            foreach (var l in log) Log("  " + l);
            if (FlatColor.Needed(noto))
            {
                Log("Adding flat-colour emoji for apps that can't read the newer format");
                // Only an extra: the font still works in most apps without it.
                try { FlatColor.Add(noto, delegate (string s) { Log("  " + s); }); }
                catch (Exception ex) { Log("  Skipped, so some apps may show blanks: " + ex.Message); }
            }
            noto.Save(outPath);
            var check = FontInfo.Read(outPath);
            if (!check.Valid || !check.IsSegoe) throw new InvalidOperationException("The new file did not come out right (family: " + check.Family + ").");
            Log("Wrote " + outPath);
            return log;
        }

        public static void MakeRecoveryKit(string outDir, string customFont)
        {
            Directory.CreateDirectory(outDir);
            string newFont = System.IO.Path.Combine(outDir, "seguiemj.new.ttf");
            if (customFont == null) ExtractBuiltInFont(newFont); else File.Copy(customFont, newFont, true);
            var info = CheckFont(newFont, "Flag font");
            if (!info.IsSegoe) throw new InvalidOperationException("That font is not named 'Segoe UI Emoji'.");

            var b = FontInfo.Read(OriginalBackup);
            var c = FontInfo.Read(SystemFont);
            string orig = (b != null && b.IsOriginal) ? OriginalBackup : (c != null && c.IsOriginal) ? SystemFont : null;
            if (orig != null) File.Copy(orig, System.IO.Path.Combine(outDir, "seguiemj.original.ttf"), true);
            else Log("Note: no original Segoe UI Emoji found, so restore.cmd needs seguiemj.original.ttf added by hand.");

            string name = new DirectoryInfo(outDir).Name;
            var ascii = new ASCIIEncoding();
            File.WriteAllText(System.IO.Path.Combine(outDir, "apply.cmd"), Crlf(Script("seguiemj.new.ttf", true)), ascii);
            File.WriteAllText(System.IO.Path.Combine(outDir, "restore.cmd"), Crlf(Script("seguiemj.original.ttf", false)), ascii);
            File.WriteAllText(System.IO.Path.Combine(outDir, "README.txt"), Crlf(RecoveryReadme.Replace("{NAME}", name)), ascii);
            Log("Recovery kit written to " + outDir);
        }

        public static void RestartWindows()
        {
            Process.Start(new ProcessStartInfo(Sys32("shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        }

        // ----------------------------------------------------------- helpers --

        static FontInfo CheckFont(string path, string what)
        {
            var i = FontInfo.Read(path);
            if (i == null) throw new FileNotFoundException(what + " not found: " + path);
            if (!i.Valid) throw new InvalidDataException(what + " is not a usable font: " + i.Error);
            if (i.Size < 1024 * 1024) throw new InvalidDataException(what + " is suspiciously small.");
            return i;
        }

        static void SaveOriginalBackup()
        {
            var cur = FontInfo.Read(SystemFont);
            if (cur == null || !cur.IsOriginal)
            {
                if (File.Exists(OriginalBackup)) Log("  Original already backed up: " + OriginalBackup);
                else Log("  Warning: Windows' current font is not Microsoft's original and there is no backup in " + BackupDir);
                return;
            }
            var old = FontInfo.Read(OriginalBackup);
            if (old != null && old.Sha256 == cur.Sha256) { Log("  Original already backed up: " + OriginalBackup); return; }
            Directory.CreateDirectory(BackupDir);
            if (old != null)
            {
                string stamp = File.GetLastWriteTime(OriginalBackup).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Move(OriginalBackup, System.IO.Path.Combine(BackupDir, "seguiemj.original-" + stamp + ".ttf"));
            }
            File.Copy(SystemFont, OriginalBackup);
            if (HashFile(OriginalBackup) != cur.Sha256) throw new IOException("The backup copy does not match the system font.");
            Log("  Backed up " + cur.ShortVersion + " to " + OriginalBackup);
        }

        static void Schedule(string source, string label)
        {
            if (!string.Equals(System.IO.Path.GetPathRoot(StageDir), System.IO.Path.GetPathRoot(SystemFont), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The staging folder is not on the Windows drive.");

            Log("Preparing the " + label);
            RemoveOurPendingOps();
            Directory.CreateDirectory(StageDir);
            File.Copy(source, StagedFile, true);
            if (HashFile(StagedFile) != HashFile(source)) throw new IOException("The prepared copy does not match the source file.");
            Run(Sys32("icacls.exe"), StagedFile, "/inheritance:r", "/grant:r",
                SidAdmins + ":F", SidSystem + ":F", SidTrustedInst + ":F",
                SidUsers + ":RX", SidAppPackages + ":RX", SidRestrictedAP + ":RX");

            Log("Unlocking C:\\Windows\\Fonts\\seguiemj.ttf (owned by TrustedInstaller)");
            Run(Sys32("takeown.exe"), "/F", SystemFont, "/A");
            Run(Sys32("icacls.exe"), SystemFont, "/grant", SidAdmins + ":F", SidSystem + ":F");

            Log("Asking Windows to swap the file during the next restart");
            if (!NativeMethods.MoveFileEx(StagedFile, SystemFont, NativeMethods.MOVEFILE_REPLACE_EXISTING | NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT))
                throw new IOException("Windows refused to schedule the replacement (error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + "). Try the Recovery kit instead.");
            if (OurPendingOps().Count == 0) throw new IOException("Windows did not record the scheduled replacement.");
            Log("Done. Restart Windows to finish.");
        }

        static List<KeyValuePair<string, string>> PendingOps()
        {
            var list = new List<KeyValuePair<string, string>>();
            using (var key = Registry.LocalMachine.OpenSubKey(SessionKey))
            {
                var raw = key == null ? null : key.GetValue(PendingValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string[];
                if (raw != null)
                    for (int i = 0; i + 1 < raw.Length; i += 2)
                        list.Add(new KeyValuePair<string, string>(raw[i], raw[i + 1]));
            }
            return list;
        }

        static List<KeyValuePair<string, string>> OurPendingOps()
        {
            return PendingOps().FindAll(delegate (KeyValuePair<string, string> p)
            {
                return p.Value.EndsWith(@"\Fonts\seguiemj.ttf", StringComparison.OrdinalIgnoreCase) ||
                       p.Key.EndsWith(StagedFile, StringComparison.OrdinalIgnoreCase);
            });
        }

        static int RemoveOurPendingOps()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(SessionKey, true))
            {
                var raw = key.GetValue(PendingValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string[];
                if (raw == null) return 0;
                var keep = new List<string>();
                int removed = 0;
                for (int i = 0; i + 1 < raw.Length; i += 2)
                {
                    if (raw[i].EndsWith(StagedFile, StringComparison.OrdinalIgnoreCase)) { removed++; continue; }
                    keep.Add(raw[i]); keep.Add(raw[i + 1]);
                }
                if (removed > 0)
                {
                    if (keep.Count == 0) key.DeleteValue(PendingValue);
                    else key.SetValue(PendingValue, keep.ToArray(), RegistryValueKind.MultiString);
                }
                return removed;
            }
        }

        static void Run(string exe, params string[] args)
        {
            var sb = new StringBuilder();
            foreach (var a in args) { if (sb.Length > 0) sb.Append(' '); sb.Append('"').Append(a).Append('"'); }
            var psi = new ProcessStartInfo(exe, sb.ToString())
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0)
                    throw new IOException(System.IO.Path.GetFileName(exe) + " failed (exit " + p.ExitCode + "): " + (output + err.Result).Trim());
            }
        }

        public static string HashFile(string path)
        {
            using (var s = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(s));
        }

        static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", ""); }
        static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
        static string Crlf(string s) { return s.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

        // ------------------------------------------------- recovery scripts --

        static string Script(string fontFile, bool keepCopy)
        {
            var s = new StringBuilder();
            s.Append("@echo off\nsetlocal EnableDelayedExpansion\n");
            s.Append("rem Emoji Flag Fix recovery kit - run from the Windows Recovery Command Prompt.\n");
            s.Append("set \"KIT=%~dp0\"\n");
            s.Append("if not exist \"%KIT%" + fontFile + "\" echo " + fontFile + " is missing next to this script. & goto end\n");
            s.Append(Finder);
            if (keepCopy) s.Append("if not exist \"%KIT%seguiemj.before-apply.ttf\" copy \"%TARGET%\" \"%KIT%seguiemj.before-apply.ttf\" >nul\n");
            s.Append("copy /Y \"%KIT%" + fontFile + "\" \"%TARGET%\"\n");
            s.Append("if errorlevel 1 echo COPY FAILED - nothing was changed. & goto end\n");
            s.Append("echo Done. Close this window and choose Continue to start Windows.\n:end\nendlocal\n");
            return s.ToString();
        }

        const string Finder =
@"set ""WINDRIVE=""
if not ""%~1""=="""" set ""WINDRIVE=%~1:"" & goto found
for %%D in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if exist ""%%D:\Windows\explorer.exe"" if exist ""%%D:\Windows\Fonts\seguiemj.ttf"" (
    if defined WINDRIVE (
      echo Found more than one Windows folder: !WINDRIVE! and %%D:
      echo Run this script again with the right letter, for example:  %~nx0 D
      goto end
    )
    set ""WINDRIVE=%%D:""
  )
)
if not defined WINDRIVE (
  echo Could not find X:\Windows\Fonts\seguiemj.ttf on any drive.
  echo Run this script again with the drive letter, for example:  %~nx0 D
  goto end
)
:found
set ""TARGET=%WINDRIVE%\Windows\Fonts\seguiemj.ttf""
echo Windows is on %WINDRIVE%
";

        const string RecoveryReadme =
@"Emoji Flag Fix recovery kit
===========================
Use this only if the normal Install button did not work.

1. Settings > System > Recovery > Advanced startup > Restart now.
2. Troubleshoot > Advanced options > Command Prompt.
   (If BitLocker asks for a recovery key, you need that key first.)
3. Drive letters are different in Recovery. Find this folder by trying:
       dir C:\{NAME}
       dir D:\{NAME}
       dir E:\{NAME}
4. Run apply.cmd from it, e.g.:   E:\{NAME}\apply.cmd
   It finds the Windows drive by itself and keeps a copy of the font it
   replaces as seguiemj.before-apply.ttf.
5. Close the window and choose Continue.

To undo: same steps, but run restore.cmd.
";
    }
}
