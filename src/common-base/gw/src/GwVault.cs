// Şifreli klasör: password-based AES-256-CBC + HMAC-SHA256 (PBKDF2), no DPAPI so it stays portable.
// Plain files live in "<root>\Açık" only while unlocked. Locking encrypts every file, verifies each blob by decrypting it
// back and comparing SHA-256 before the plain copy is removed; old blobs are only removed after all new blobs verified.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

static class Vault
{
    const int Iter = 200000;
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("GWK1");
    public static string DataDir(string root) { return Path.Combine(root, ".kasa"); }
    public static string OpenDir(string root) { return Path.Combine(root, "Açık"); }
    static string Meta(string root) { return Path.Combine(DataDir(root), "kasa.json"); }
    public static bool Exists(string root) { return File.Exists(Meta(root)); }
    public static bool IsOpen(string root) { string o = OpenDir(root); return Directory.Exists(o) && Directory.EnumerateFileSystemEntries(o).Any(); }
    public static int BlobCount(string root) { try { return Directory.GetFiles(DataDir(root), "*.gkf").Length; } catch { return 0; } }

    static void Keys(string pw, byte[] salt, out byte[] enc, out byte[] mac)
    {
        using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(pw), salt, Iter)) { byte[] k = kdf.GetBytes(64); enc = k.Take(32).ToArray(); mac = k.Skip(32).ToArray(); }
    }
    static byte[] Check(byte[] mac) { using (HMACSHA256 h = new HMACSHA256(mac)) return h.ComputeHash(Encoding.ASCII.GetBytes("GW-KASA-CHECK")); }

    public static string Create(string root, string pw)
    {
        if (Exists(root)) return "Şifreli klasör zaten var";
        if (pw == null || pw.Length < 6) return "Şifre en az 6 karakter olmalı";
        Directory.CreateDirectory(DataDir(root)); Directory.CreateDirectory(OpenDir(root));
        try { new DirectoryInfo(DataDir(root)).Attributes |= FileAttributes.Hidden; } catch { }
        byte[] salt = new byte[16]; using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(salt);
        byte[] enc, mac; Keys(pw, salt, out enc, out mac);
        Dictionary<string, object> m = new Dictionary<string, object> { { "v", 1 }, { "iter", Iter }, { "salt", Convert.ToBase64String(salt) }, { "check", Convert.ToBase64String(Check(mac)) } };
        File.WriteAllText(Meta(root), new JavaScriptSerializer().Serialize(m));
        return "ok";
    }
    static bool Unlock(string root, string pw, out byte[] enc, out byte[] mac)
    {
        enc = mac = null; if (!Exists(root) || string.IsNullOrEmpty(pw)) return false;
        Dictionary<string, object> m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Meta(root)));
        Keys(pw, Convert.FromBase64String((string)m["salt"]), out enc, out mac);
        byte[] want = Convert.FromBase64String((string)m["check"]), got = Check(mac);
        int diff = want.Length ^ got.Length; for (int i = 0; i < Math.Min(want.Length, got.Length); i++) diff |= want[i] ^ got[i];
        return diff == 0;
    }

    class MacStream : Stream
    {
        Stream inner; HMACSHA256 h;
        public MacStream(Stream s, HMACSHA256 hm) { inner = s; h = hm; }
        public override void Write(byte[] b, int o, int c) { h.TransformBlock(b, o, c, null, 0); inner.Write(b, o, c); }
        public override bool CanRead { get { return false; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return true; } }
        public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { inner.Flush(); } public override int Read(byte[] b, int o, int c) { throw new NotSupportedException(); }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); } public override void SetLength(long v) { throw new NotSupportedException(); }
    }

    static byte[] Sha(string path) { using (SHA256 s = SHA256.Create()) using (FileStream f = File.OpenRead(path)) return s.ComputeHash(f); }

    static void EncryptFile(string src, string rel, string dst, byte[] enc, byte[] mac)
    {
        using (FileStream outF = new FileStream(dst, FileMode.CreateNew, FileAccess.Write))
        using (HMACSHA256 h = new HMACSHA256(mac))
        using (Aes aes = Aes.Create())
        {
            aes.Key = enc; aes.GenerateIV(); aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
            outF.Write(Magic, 0, 4); outF.Write(aes.IV, 0, 16);
            h.TransformBlock(Magic, 0, 4, null, 0); h.TransformBlock(aes.IV, 0, 16, null, 0);
            MacStream ms = new MacStream(outF, h);
            using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
            {
                byte[] name = Encoding.UTF8.GetBytes(rel); cs.Write(BitConverter.GetBytes(name.Length), 0, 4); cs.Write(name, 0, name.Length);
                using (FileStream inF = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read)) inF.CopyTo(cs);
                cs.FlushFinalBlock();
                h.TransformFinalBlock(new byte[0], 0, 0);
                outF.Write(h.Hash, 0, 32); outF.Flush(true);
            }
        }
    }
    // decrypts a blob; writes the content to outPath (or only hashes it when outPath is null). Returns relative path, or null when the blob is damaged / wrong key.
    static string DecryptFile(string blob, string outRoot, byte[] enc, byte[] mac, out byte[] sha)
    {
        sha = null;
        using (FileStream f = File.OpenRead(blob))
        {
            if (f.Length < 4 + 16 + 16 + 32) return null;
            byte[] head = new byte[20]; f.Read(head, 0, 20);
            for (int i = 0; i < 4; i++) if (head[i] != Magic[i]) return null;
            long ctLen = f.Length - 20 - 32;
            using (HMACSHA256 h = new HMACSHA256(mac))
            {
                h.TransformBlock(head, 0, 20, null, 0);
                byte[] buf = new byte[81920]; long left = ctLen;
                while (left > 0) { int n = f.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (n <= 0) return null; h.TransformBlock(buf, 0, n, null, 0); left -= n; }
                h.TransformFinalBlock(new byte[0], 0, 0);
                byte[] tag = new byte[32]; f.Read(tag, 0, 32);
                int diff = 0; for (int i = 0; i < 32; i++) diff |= tag[i] ^ h.Hash[i]; if (diff != 0) return null;
            }
            f.Position = 20;
            using (Aes aes = Aes.Create())
            {
                aes.Key = enc; aes.IV = head.Skip(4).Take(16).ToArray(); aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                using (SubStream sub = new SubStream(f, ctLen))
                using (CryptoStream cs = new CryptoStream(sub, aes.CreateDecryptor(), CryptoStreamMode.Read))
                using (SHA256 s = SHA256.Create())
                {
                    byte[] lb = ReadN(cs, 4); int nl = BitConverter.ToInt32(lb, 0); if (nl <= 0 || nl > 4096) return null;
                    string rel = Encoding.UTF8.GetString(ReadN(cs, nl));
                    if (!SafeRel(rel)) return null;
                    Stream outS = Stream.Null; string outPath = null;
                    if (outRoot != null) { outPath = Path.Combine(outRoot, rel); Directory.CreateDirectory(Path.GetDirectoryName(outPath)); if (File.Exists(outPath)) outPath = Unique(outPath); outS = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write); }
                    using (outS)
                    {
                        byte[] buf = new byte[81920]; int n;
                        while ((n = cs.Read(buf, 0, buf.Length)) > 0) { s.TransformBlock(buf, 0, n, null, 0); outS.Write(buf, 0, n); }
                        s.TransformFinalBlock(new byte[0], 0, 0); sha = s.Hash;
                    }
                    return rel;
                }
            }
        }
    }
    static byte[] ReadN(Stream s, int n) { byte[] b = new byte[n]; int o = 0; while (o < n) { int r = s.Read(b, o, n - o); if (r <= 0) throw new EndOfStreamException(); o += r; } return b; }
    static bool SafeRel(string rel) { return rel.Length > 0 && !Path.IsPathRooted(rel) && !rel.Split('\\', '/').Any(p => p == ".." || p.Length == 0) && rel.IndexOfAny(Path.GetInvalidPathChars()) < 0; }
    static string Unique(string p) { string d = Path.GetDirectoryName(p), n = Path.GetFileNameWithoutExtension(p), e = Path.GetExtension(p); for (int i = 2; ; i++) { string c = Path.Combine(d, n + " (" + i + ")" + e); if (!File.Exists(c)) return c; } }

    class SubStream : Stream
    {
        Stream s; long left;
        public SubStream(Stream inner, long len) { s = inner; left = len; }
        public override int Read(byte[] b, int o, int c) { if (left <= 0) return 0; int n = s.Read(b, o, (int)Math.Min(c, left)); left -= n; return n; }
        public override bool CanRead { get { return true; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { } public override long Seek(long o, SeekOrigin so) { throw new NotSupportedException(); } public override void SetLength(long v) { throw new NotSupportedException(); }
        public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
    }

    public static string Open(string root, string pw, out int count)
    {
        count = 0; byte[] enc, mac;
        if (!Unlock(root, pw, out enc, out mac)) return "Şifre yanlış";
        string od = OpenDir(root); Directory.CreateDirectory(od);
        if (IsOpen(root)) return "ok";   // already unlocked
        int bad = 0;
        foreach (string b in Directory.GetFiles(DataDir(root), "*.gkf"))
        {
            byte[] sha; string rel = null;
            try { rel = DecryptFile(b, od, enc, mac, out sha); } catch { }
            if (rel == null) bad++; else count++;
        }
        return bad > 0 ? "ok " + bad + " dosya açılamadı (bozuk)" : "ok";
    }

    public static string Lock(string root, string pw, out int count)
    {
        count = 0; byte[] enc, mac;
        if (!Unlock(root, pw, out enc, out mac)) return "Şifre yanlış";
        string od = OpenDir(root), dd = DataDir(root);
        if (!Directory.Exists(od)) return "ok";
        string[] oldBlobs = Directory.GetFiles(dd, "*.gkf");
        string[] files = Directory.GetFiles(od, "*", SearchOption.AllDirectories).Where(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0).ToArray();
        List<string> made = new List<string>();
        try
        {
            foreach (string f in files)
            {
                string rel = f.Substring(od.Length).TrimStart('\\');
                string tmp = Path.Combine(dd, Guid.NewGuid().ToString("N") + ".tmp");
                made.Add(tmp);
                EncryptFile(f, rel, tmp, enc, mac);
                byte[] sha; string back = DecryptFile(tmp, null, enc, mac, out sha);
                if (back != rel || !sha.SequenceEqual(Sha(f))) throw new IOException("doğrulama başarısız: " + rel);
            }
        }
        catch (Exception ex)
        {
            foreach (string t in made) try { File.Delete(t); } catch { }
            return "Kilitlenemedi, hiçbir dosyaya dokunulmadı: " + ex.Message;
        }
        // all verified: activate new blobs, drop the old ones, then remove the plain copies
        List<string> active = new List<string>();
        foreach (string t in made) { string g = Path.ChangeExtension(t, ".gkf"); File.Move(t, g); active.Add(g); }
        foreach (string o in oldBlobs) try { File.Delete(o); } catch { }
        int left = 0;
        foreach (string f in files) { try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); count++; } catch { left++; } }
        foreach (string d in Directory.GetDirectories(od, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length)) try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        return left > 0 ? "ok " + left + " dosya kullanımda olduğu için açık kopyası silinemedi (şifreli kopyası alındı)" : "ok";
    }

    public static int SelfTest(string dir)
    {
        string root = Path.Combine(dir, "kasa-test"), log = Path.Combine(dir, "vaulttest.txt");
        StringBuilder sb = new StringBuilder();
        try
        {
            sb.AppendLine("create " + Create(root, "test-şifre-123"));
            string od = OpenDir(root); Directory.CreateDirectory(Path.Combine(od, "alt klasör"));
            File.WriteAllText(Path.Combine(od, "not.txt"), "merhaba dünya ğüşıöç");
            byte[] big = new byte[3 * 1024 * 1024 + 7]; new Random(5).NextBytes(big); File.WriteAllBytes(Path.Combine(od, "alt klasör", "veri.bin"), big);
            int n; sb.AppendLine("lock-wrongpw " + Lock(root, "yanlis", out n));
            sb.AppendLine("lock " + Lock(root, "test-şifre-123", out n) + " n=" + n + " blobs=" + BlobCount(root) + " openAfter=" + IsOpen(root));
            sb.AppendLine("open-wrongpw " + Open(root, "yanlis", out n));
            sb.AppendLine("open " + Open(root, "test-şifre-123", out n) + " n=" + n);
            bool same = File.ReadAllText(Path.Combine(od, "not.txt")) == "merhaba dünya ğüşıöç" && File.ReadAllBytes(Path.Combine(od, "alt klasör", "veri.bin")).SequenceEqual(big);
            sb.AppendLine("roundtrip " + same);
            File.WriteAllText(Path.Combine(od, "yeni.txt"), "ikinci");
            sb.AppendLine("lock2 " + Lock(root, "test-şifre-123", out n) + " n=" + n + " blobs=" + BlobCount(root));
            sb.AppendLine("open2 " + Open(root, "test-şifre-123", out n) + " n=" + n + " yeni=" + File.Exists(Path.Combine(od, "yeni.txt")));
            // tamper test
            string anyBlob = null;
            Lock(root, "test-şifre-123", out n); anyBlob = Directory.GetFiles(DataDir(root), "*.gkf")[0];
            byte[] bb = File.ReadAllBytes(anyBlob); bb[30] ^= 1; File.WriteAllBytes(anyBlob, bb);
            sb.AppendLine("tampered-open " + Open(root, "test-şifre-123", out n) + " n=" + n);
        }
        catch (Exception ex) { sb.AppendLine("EX " + ex); }
        try { Directory.Delete(root, true); } catch { }
        File.WriteAllText(log, sb.ToString());
        return 0;
    }
}
