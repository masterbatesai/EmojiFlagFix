// Finds and removes extra copies of "Segoe UI Emoji" that were installed for one user.
//
// Opening a renamed font and clicking Install puts it in that user's own fonts folder.
// Windows then gives apps that copy instead of C:\Windows\Fonts\seguiemj.ttf, so
// installing or restoring the system font seems to do nothing.
// Used by the app and by EmojiFlagFix.ps1.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace EmojiFlagFix
{
    public class UserFont
    {
        public string Sid, ValueName, File;
        public override string ToString() { return File; }
    }

    public static class UserFonts
    {
        const string Family = "Segoe UI Emoji";
        const string FontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
        const string ProfilesKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\";

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern bool RemoveFontResourceEx(string file, uint flags, IntPtr reserved);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

        // Looks at every signed-in user, not just the current one: when a standard user
        // runs the app with an administrator's password, "current" is the administrator.
        public static List<UserFont> Find()
        {
            var found = new List<UserFont>();
            foreach (string sid in Registry.Users.GetSubKeyNames())
            {
                bool person = sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-12-1-", StringComparison.Ordinal);
                if (!person || sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using (var key = Registry.Users.OpenSubKey(sid + "\\" + FontsKey))
                    {
                        if (key == null) continue;
                        foreach (string name in key.GetValueNames())
                        {
                            if (!name.StartsWith(Family, StringComparison.OrdinalIgnoreCase)) continue;
                            string file = key.GetValue(name) as string;
                            if (string.IsNullOrEmpty(file)) continue;
                            string folder = FontsFolder(sid);
                            if (!Path.IsPathRooted(file)) { if (folder == null) continue; file = Path.Combine(folder, file); }
                            if (File.Exists(file)) found.Add(new UserFont { Sid = sid, ValueName = name, File = Path.GetFullPath(file) });
                        }
                    }
                }
                catch (UnauthorizedAccessException) { } // another user, and we aren't elevated
                catch (System.Security.SecurityException) { }
            }
            return found;
        }

        // Keeps a copy in backupDir, then uninstalls the font for that user.
        public static void Remove(UserFont f, string backupDir, Action<string> log)
        {
            string family = SfntFont.Load(f.File).FamilyName;
            if (family != Family) throw new InvalidDataException(f.File + " is '" + family + "', not '" + Family + "'. Left alone.");

            Directory.CreateDirectory(backupDir);
            string name = Path.GetFileNameWithoutExtension(f.File), ext = Path.GetExtension(f.File), hash = Hash(f.File);
            string copy = Path.Combine(backupDir, name + ext);
            for (int i = 2; File.Exists(copy) && Hash(copy) != hash; i++) copy = Path.Combine(backupDir, name + "-" + i + ext);
            if (!File.Exists(copy)) File.Copy(f.File, copy);
            if (Hash(copy) != hash) throw new IOException("The backup copy does not match " + f.File + ".");
            log("Saved a copy to " + copy);

            using (var key = Registry.Users.OpenSubKey(f.Sid + "\\" + FontsKey, true))
            {
                if (key == null) throw new IOException("Could not open that user's font list.");
                key.DeleteValue(f.ValueName, false);
            }
            for (int i = 0; i < 20 && RemoveFontResourceEx(f.File, 0, IntPtr.Zero); i++) { }
            IntPtr ignored;
            SendMessageTimeout(new IntPtr(0xFFFF), 0x1D, IntPtr.Zero, IntPtr.Zero, 2, 2000, out ignored); // WM_FONTCHANGE
            log("Uninstalled " + f.File);

            // Only ever delete a plain file inside that user's own fonts folder.
            string folder = FontsFolder(f.Sid);
            bool own = folder != null && string.Equals(Path.GetDirectoryName(f.File), folder, StringComparison.OrdinalIgnoreCase)
                       && !IsLink(folder) && !IsLink(f.File);
            if (!own) { log("  The file itself was left in place."); return; }
            try { File.Delete(f.File); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                log("  An app still has the file open, so it stays on disk. Windows won't load it again.");
            }
        }

        static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

        static string FontsFolder(string sid)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(ProfilesKey + sid))
            {
                string home = key == null ? null : key.GetValue("ProfileImagePath") as string;
                return home == null ? null : Path.Combine(home, @"AppData\Local\Microsoft\Windows\Fonts");
            }
        }

        static string Hash(string path)
        {
            using (var s = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(s));
        }
    }
}
