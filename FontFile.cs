// Minimal TrueType/OpenType reader/writer used by EmojiFlagFix.ps1.
// It can read the table directory and the 'name' table, swap name records
// between two fonts (what the guide does by hand with ttx), and write the
// font back with correct table checksums and head.checkSumAdjustment.
// Written for C# 5 so it compiles in Windows PowerShell 5.1 as well as pwsh 7.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace EmojiFlagFix
{
    public class NameRecord
    {
        public ushort PlatformId;
        public ushort EncodingId;
        public ushort LanguageId;
        public ushort NameId;
        public byte[] Data;

        public string Text { get { return SfntFont.DecodeName(PlatformId, Data); } }

        public bool SameKey(NameRecord o)
        {
            return o.PlatformId == PlatformId && o.EncodingId == EncodingId &&
                   o.LanguageId == LanguageId && o.NameId == NameId;
        }

        public override string ToString()
        {
            return string.Format("nameID={0} platformID={1} platEncID={2} langID=0x{3:x}: {4}",
                NameId, PlatformId, EncodingId, LanguageId, Text);
        }
    }

    public class SfntFont
    {
        public uint SfntVersion;
        public List<string> Tags = new List<string>();
        public Dictionary<string, byte[]> Tables = new Dictionary<string, byte[]>();
        public List<NameRecord> Names = new List<NameRecord>();
        ushort nameFormat;
        List<byte[]> langTags = new List<byte[]>();

        public static SfntFont Load(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 12) throw new InvalidDataException("File is too small to be a font.");
            uint ver = U32(b, 0);
            if (ver == 0x74746366) throw new InvalidDataException("Font collections (.ttc) are not supported.");
            if (ver != 0x00010000 && ver != 0x4F54544F && ver != 0x74727565)
                throw new InvalidDataException("Not a TrueType/OpenType font file.");

            int n = U16(b, 4);
            if (12 + 16 * n > b.Length) throw new InvalidDataException("Truncated table directory.");

            var f = new SfntFont();
            f.SfntVersion = ver;
            for (int i = 0; i < n; i++)
            {
                int r = 12 + 16 * i;
                string tag = Encoding.ASCII.GetString(b, r, 4);
                uint off = U32(b, r + 8), len = U32(b, r + 12);
                if ((long)off + len > b.Length)
                    throw new InvalidDataException("Table '" + tag + "' points outside the file.");
                var t = new byte[len];
                Buffer.BlockCopy(b, (int)off, t, 0, (int)len);
                if (!f.Tables.ContainsKey(tag)) { f.Tags.Add(tag); f.Tables[tag] = t; }
            }
            if (f.Tables.ContainsKey("name")) f.ParseNames(f.Tables["name"]);
            return f;
        }

        void ParseNames(byte[] t)
        {
            nameFormat = U16(t, 0);
            int count = U16(t, 2);
            int storage = U16(t, 4);
            for (int i = 0; i < count; i++)
            {
                int r = 6 + 12 * i;
                var rec = new NameRecord
                {
                    PlatformId = U16(t, r),
                    EncodingId = U16(t, r + 2),
                    LanguageId = U16(t, r + 4),
                    NameId = U16(t, r + 6)
                };
                int len = U16(t, r + 8), off = U16(t, r + 10);
                if (storage + off + len > t.Length) continue; // skip broken record
                rec.Data = Slice(t, storage + off, len);
                Names.Add(rec);
            }
            if (nameFormat == 1)
            {
                int p = 6 + 12 * count;
                int lc = U16(t, p);
                for (int j = 0; j < lc; j++)
                {
                    int len = U16(t, p + 2 + 4 * j), off = U16(t, p + 4 + 4 * j);
                    langTags.Add(Slice(t, storage + off, len));
                }
            }
        }

        byte[] BuildNameTable()
        {
            Names.Sort(delegate (NameRecord a, NameRecord b)
            {
                int c = a.PlatformId.CompareTo(b.PlatformId); if (c != 0) return c;
                c = a.EncodingId.CompareTo(b.EncodingId); if (c != 0) return c;
                c = a.LanguageId.CompareTo(b.LanguageId); if (c != 0) return c;
                return a.NameId.CompareTo(b.NameId);
            });
            int headerLen = 6 + 12 * Names.Count + (nameFormat == 1 ? 2 + 4 * langTags.Count : 0);
            var header = new byte[headerLen];
            var storage = new MemoryStream();
            W16(header, 0, nameFormat);
            W16(header, 2, Names.Count);
            W16(header, 4, headerLen);
            for (int i = 0; i < Names.Count; i++)
            {
                int r = 6 + 12 * i;
                var n = Names[i];
                W16(header, r, n.PlatformId);
                W16(header, r + 2, n.EncodingId);
                W16(header, r + 4, n.LanguageId);
                W16(header, r + 6, n.NameId);
                W16(header, r + 8, n.Data.Length);
                W16(header, r + 10, (int)storage.Length);
                storage.Write(n.Data, 0, n.Data.Length);
            }
            if (nameFormat == 1)
            {
                int p = 6 + 12 * Names.Count;
                W16(header, p, langTags.Count);
                for (int j = 0; j < langTags.Count; j++)
                {
                    W16(header, p + 2 + 4 * j, langTags[j].Length);
                    W16(header, p + 4 + 4 * j, (int)storage.Length);
                    storage.Write(langTags[j], 0, langTags[j].Length);
                }
            }
            if (storage.Length > 0xFFFF) throw new InvalidDataException("name table strings exceed 64 KB.");
            var result = new byte[headerLen + storage.Length];
            Buffer.BlockCopy(header, 0, result, 0, headerLen);
            Buffer.BlockCopy(storage.ToArray(), 0, result, headerLen, (int)storage.Length);
            return result;
        }

        public void Save(string path)
        {
            if (Tables.ContainsKey("name")) Tables["name"] = BuildNameTable();

            var sorted = new List<string>(Tags);
            sorted.Sort(string.CompareOrdinal);
            int n = sorted.Count;
            int entrySelector = 0;
            while ((1 << (entrySelector + 1)) <= n) entrySelector++;
            int searchRange = (1 << entrySelector) * 16;
            int rangeShift = n * 16 - searchRange;

            byte[] head;
            if (Tables.TryGetValue("head", out head))
            {
                if (head.Length < 12) throw new InvalidDataException("head table is too short.");
                head = (byte[])head.Clone();
                W32(head, 8, 0); // checkSumAdjustment is computed over the file with this set to 0
                Tables["head"] = head;
            }

            long total = 12 + 16 * n;
            foreach (var tag in sorted) total += (Tables[tag].Length + 3) & ~3;
            var file = new byte[total];

            W32(file, 0, SfntVersion);
            W16(file, 4, n);
            W16(file, 6, searchRange);
            W16(file, 8, entrySelector);
            W16(file, 10, rangeShift);

            int offset = 12 + 16 * n;
            int headOffset = -1;
            for (int i = 0; i < n; i++)
            {
                string tag = sorted[i];
                byte[] data = Tables[tag];
                int r = 12 + 16 * i;
                byte[] tagBytes = Encoding.ASCII.GetBytes(tag);
                Buffer.BlockCopy(tagBytes, 0, file, r, 4);
                W32(file, r + 4, Checksum(data));
                W32(file, r + 8, (uint)offset);
                W32(file, r + 12, (uint)data.Length);
                Buffer.BlockCopy(data, 0, file, offset, data.Length);
                if (tag == "head") headOffset = offset;
                offset += (data.Length + 3) & ~3;
            }
            if (headOffset >= 0)
            {
                uint adj = unchecked(0xB1B0AFBA - Checksum(file));
                W32(file, headOffset + 8, adj);
                W32(Tables["head"], 8, adj);
            }
            File.WriteAllBytes(path, file);
        }

        // ---- queries -------------------------------------------------------

        public bool HasTable(string tag) { return Tables.ContainsKey(tag); }

        public string GetName(int nameId)
        {
            NameRecord best = null; int bestScore = -1;
            foreach (var r in Names)
            {
                if (r.NameId != nameId) continue;
                int score = 0;
                if (r.PlatformId == 3 && r.LanguageId == 0x409) score = 4;
                else if (r.PlatformId == 3) score = 3;
                else if (r.PlatformId == 0) score = 2;
                else if (r.PlatformId == 1 && r.LanguageId == 0) score = 1;
                if (score > bestScore) { best = r; bestScore = score; }
            }
            return best == null ? null : best.Text;
        }

        public string FamilyName { get { return GetName(1); } }

        // Copies name records from 'donor' into 'target' for every target record
        // whose text contains 'match' (ignoring case, spaces, '-' and '_').
        // Records are paired by nameID + platformID + platEncID + langID, exactly
        // like the manual ttx procedure. Returns a human readable log.
        public static List<string> CopyNames(SfntFont target, SfntFont donor, string match)
        {
            var log = new List<string>();
            string key = Normalize(match);
            foreach (var r in target.Names)
            {
                string text = r.Text;
                if (Normalize(text).IndexOf(key, StringComparison.Ordinal) < 0) continue;
                NameRecord d = donor.Names.Find(delegate (NameRecord x) { return x.SameKey(r); });
                if (d == null)
                {
                    log.Add("SKIPPED (no record with the same IDs in the Segoe font): " + r);
                    continue;
                }
                log.Add(string.Format("nameID {0} (platform {1}, lang 0x{2:x}): \"{3}\" -> \"{4}\"",
                    r.NameId, r.PlatformId, r.LanguageId, text, d.Text));
                r.Data = (byte[])d.Data.Clone();
            }
            return log;
        }

        public void SetNameText(NameRecord r, string text)
        {
            r.Data = (r.PlatformId == 0 || r.PlatformId == 3)
                ? Encoding.BigEndianUnicode.GetBytes(text)
                : Encoding.GetEncoding(28591).GetBytes(text);
        }

        // ---- helpers -------------------------------------------------------

        static string Normalize(string s)
        {
            return (s ?? "").Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
        }

        public static string DecodeName(ushort platform, byte[] d)
        {
            if (d == null) return "";
            if (platform == 0 || platform == 3) return Encoding.BigEndianUnicode.GetString(d);
            return Encoding.GetEncoding(28591).GetString(d);
        }

        public static uint Checksum(byte[] d)
        {
            unchecked
            {
                uint sum = 0; int i = 0;
                for (; i + 4 <= d.Length; i += 4) sum += U32(d, i);
                if (i < d.Length)
                {
                    uint last = 0;
                    for (int k = 0; k < 4; k++) { last <<= 8; if (i + k < d.Length) last |= d[i + k]; }
                    sum += last;
                }
                return sum;
            }
        }

        static byte[] Slice(byte[] b, int off, int len)
        {
            var r = new byte[len]; Buffer.BlockCopy(b, off, r, 0, len); return r;
        }
        static ushort U16(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }
        static uint U32(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        }
        static void W16(byte[] b, int o, int v) { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; }
        static void W32(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
        }
    }

    public static class NativeMethods
    {
        public const int MOVEFILE_REPLACE_EXISTING = 0x1;
        public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
    }
}
