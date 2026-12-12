using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace ForHonorQuickActions
{
// No account values, raw exceptions or file paths are passed to IncidentReporting.
internal sealed class SavedAccount
{
    public Guid Key = Guid.NewGuid();
    public string Alias;
    public string Identity;
    public string Evidence = "";
    public string TargetIdentity = "";
    public bool FreshLogin;
    public byte[][] Files;
    public override string ToString() { return Alias; }
}

internal sealed class AccountStore
{
    internal const int MaxFile = 8 * 1024 * 1024;
    internal static readonly string[] Names = { "ConnectSecureStorage.dat", "settings.yaml", "user.dat" };
    internal readonly string Root;
    internal Func<byte[], byte[]> Protect = delegate(byte[] bytes) { return ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); };
    internal Func<byte[], byte[]> Unprotect = delegate(byte[] bytes) { return ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser); };
    internal AccountStore(string root) { Root = Path.GetFullPath(root); }
    internal static AccountStore Default()
    {
        return new AccountStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForHonorQuickActions", "accounts"));
    }
    internal bool Pending { get { return File.Exists(Path.Combine(Root, "pending.bin")); } }

    internal static void CheckPath(string path)
    {
        for (var p = Path.GetFullPath(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked paths are unsupported.");
    }
    private void Prepare()
    {
        CheckPath(Root);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        var user = WindowsIdentity.GetCurrent().User;
        foreach (var sid in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.CreateDirectory(Root, security);
        Directory.SetAccessControl(Root, security);
    }
    internal static byte[] ReadBounded(string path)
    {
        CheckPath(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length > MaxFile || stream.Length < 0) throw new InvalidDataException();
            var data = new byte[(int)stream.Length];
            int offset = 0, n;
            while (offset < data.Length && (n = stream.Read(data, offset, data.Length - offset)) > 0) offset += n;
            if (offset != data.Length) throw new EndOfStreamException();
            return data;
        }
    }
    internal static void Validate(SavedAccount a, bool rollback = false)
    {
        Guid id;
        if (a == null || a.Key == Guid.Empty || a.Files == null || a.Files.Length != Names.Length ||
            a.Files.Any(f => f != null && f.Length > MaxFile)) throw new InvalidDataException();
        if (!rollback && (!Guid.TryParse(a.Identity, out id) || id == Guid.Empty ||
            a.Files[0] == null || a.Files[0].Length == 0)) throw new InvalidDataException();
        if (a.Alias == null || a.Alias.Length > 32 || a.Alias.Any(char.IsControl)) throw new InvalidDataException();
        if (a.Evidence == null || a.Evidence.Length > 64) throw new InvalidDataException();
        if (a.TargetIdentity == null || a.TargetIdentity.Length > 36) throw new InvalidDataException();
    }
    private byte[] Encode(SavedAccount a, bool rollback)
    {
        Validate(a, rollback);
        using (var memory = new MemoryStream())
        {
            using (var writer = new BinaryWriter(memory, Encoding.UTF8, true))
            {
                writer.Write(3); writer.Write(a.Key.ToByteArray()); writer.Write(a.Alias); writer.Write(a.Identity ?? ""); writer.Write(a.Evidence); writer.Write(a.TargetIdentity); writer.Write(a.FreshLogin);
                foreach (var file in a.Files) { writer.Write(file == null ? -1 : file.Length); if (file != null) writer.Write(file); }
            }
            var plain = memory.ToArray();
            try { return Protect(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
    }
    private SavedAccount Decode(string path, bool rollback)
    {
        CheckPath(path);
        byte[] encrypted;
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length > MaxFile * 4 || stream.Length < 1) throw new InvalidDataException();
            encrypted = new byte[(int)stream.Length];
            int offset = 0, n;
            while (offset < encrypted.Length && (n = stream.Read(encrypted, offset, encrypted.Length - offset)) > 0) offset += n;
            if (offset != encrypted.Length) throw new EndOfStreamException();
        }
        var plain = Unprotect(encrypted);
        try
        {
            using (var reader = new BinaryReader(new MemoryStream(plain), Encoding.UTF8))
            {
                if (reader.ReadInt32() != 3) throw new InvalidDataException();
                var a = new SavedAccount { Key = new Guid(reader.ReadBytes(16)), Alias = reader.ReadString(), Identity = reader.ReadString(), Evidence = reader.ReadString(), TargetIdentity = reader.ReadString(), FreshLogin = reader.ReadBoolean(), Files = new byte[Names.Length][] };
                for (int i = 0; i < Names.Length; i++)
                {
                    int length = reader.ReadInt32();
                    if (length < -1 || length > MaxFile) throw new InvalidDataException();
                    if (length >= 0) { a.Files[i] = reader.ReadBytes(length); if (a.Files[i].Length != length) throw new EndOfStreamException(); }
                }
                if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException();
                Validate(a, rollback); if (!rollback) a.Identity = new Guid(a.Identity).ToString("D"); return a;
            }
        }
        finally { Array.Clear(plain, 0, plain.Length); }
    }
    private void Write(string name, SavedAccount a, bool rollback)
    {
        Prepare();
        var bytes = Encode(a, rollback);
        var destination = Path.Combine(Root, name);
        var temporary = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        CheckPath(destination);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal List<SavedAccount> Load()
    {
        if (!Directory.Exists(Root)) return new List<SavedAccount>();
        CheckPath(Root);
        var result = new List<SavedAccount>();
        foreach (var file in Directory.GetFiles(Root, "*.bin"))
        {
            Guid key;
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out key)) continue;
            var a = Decode(file, false);
            if (a.Key != key || result.Any(x => x.Identity == a.Identity)) throw new InvalidDataException();
            result.Add(a);
        }
        return result.OrderBy(a => a.Alias, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal SavedAccount Save(SavedAccount a)
    {
        Validate(a);
        a.Identity = new Guid(a.Identity).ToString("D");
        var existing = Load().FirstOrDefault(x => x.Identity == a.Identity);
        if (existing != null) { a.Key = existing.Key; a.Alias = existing.Alias; }
        Write(a.Key.ToString("N") + ".bin", a, false); return a;
    }
    internal void Rename(SavedAccount a, string alias)
    { a.Alias = alias.Trim(); Validate(a); if (a.Alias.Length == 0) throw new InvalidDataException(); Write(a.Key.ToString("N") + ".bin", a, false); }
    internal void Forget(SavedAccount a)
    {
        var checkpoint = Checkpoint();
        if (checkpoint != null && checkpoint.Identity == a.Identity)
        { checkpoint.Identity = ""; Write("current.bin", checkpoint, true); }
        var path = Path.Combine(Root, a.Key.ToString("N") + ".bin"); CheckPath(path); File.Delete(path);
    }
    internal void Begin(SavedAccount rollback)
    { if (Pending) throw new IOException(); Write("pending.bin", rollback, true); }
    internal SavedAccount Rollback() { return Decode(Path.Combine(Root, "pending.bin"), true); }
    internal SavedAccount Checkpoint()
    { var path = Path.Combine(Root, "current.bin"); return File.Exists(path) ? Decode(path, true) : null; }
    internal void RememberCurrent(SavedAccount a, string log, bool freshLogin = false)
    {
        // A checkpoint needs fingerprints, never another retained session copy.
        Write("current.bin", new SavedAccount { Identity = a.Identity, Alias = "", Files = UbisoftSession.Fingerprints(a.Files), Evidence = UbisoftSession.LoginEvidence(log), FreshLogin = freshLogin }, true);
    }
    internal void Commit() { var p = Path.Combine(Root, "pending.bin"); CheckPath(p); File.Delete(p); }
}

internal static class UbisoftSession
{
    internal static string DataFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ubisoft Game Launcher"); } }
    internal static string LogPath(string launcher) { return Path.Combine(Path.GetDirectoryName(launcher), "logs", "launcher_log.txt"); }
    internal static string Identity(string text)
    {
        var matches = Regex.Matches(text, @"\bUser:\s*([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\b");
        return matches.Count == 0 ? null : new Guid(matches[matches.Count - 1].Groups[1].Value).ToString("D");
    }
    internal static byte[] ReadLog(string path)
    {
        AccountStore.CheckPath(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            // Launcher logs can be large; only the newest bounded tail is relevant.
            stream.Position = Math.Max(0, stream.Length - 2 * 1024 * 1024);
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[8192]; int n;
                while (memory.Length < 2 * 1024 * 1024 && (n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, 2 * 1024 * 1024 - memory.Length))) > 0)
                    memory.Write(buffer, 0, n);
                return memory.ToArray();
            }
        }
    }
    internal static string ReadIdentity(string log) { return Identity(Encoding.UTF8.GetString(ReadLog(log))); }
    internal static string LoginEvidence(string log)
    {
        if (!File.Exists(log)) return "";
        var text = Encoding.UTF8.GetString(ReadLog(log));
        var lines = text.Split('\n').Where(line => Identity(line) != null);
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "");
    }
    private static bool SameFiles(SavedAccount a, SavedAccount b)
    {
        for (int i = 0; i < AccountStore.Names.Length; i++)
            if ((a.Files[i] == null) != (b.Files[i] == null) || (a.Files[i] != null && !a.Files[i].SequenceEqual(b.Files[i]))) return false;
        return true;
    }
    internal static byte[][] Fingerprints(byte[][] files)
    {
        using (var sha = SHA256.Create()) return files.Select(file => file == null ? null : sha.ComputeHash(file)).ToArray();
    }
    internal static string ResolveIdentity(AccountStore store, string folder, string log)
    {
        var current = Capture(folder, "", "", true);
        var checkpoint = store.Checkpoint();
        if (checkpoint != null && (SameFiles(checkpoint, new SavedAccount { Files = Fingerprints(current.Files) }) ||
            (checkpoint.FreshLogin && checkpoint.Evidence == LoginEvidence(log))))
            return string.IsNullOrEmpty(checkpoint.Identity) ? null : checkpoint.Identity;
        var known = store.Load().FirstOrDefault(a => SameFiles(a, current));
        if (known != null) return known.Identity;
        // After recovery, unchanged login markers describe the superseded session.
        if (checkpoint != null && checkpoint.Evidence == LoginEvidence(log)) return null;
        return File.Exists(log) ? ReadIdentity(log) : null;
    }
    internal static SavedAccount Capture(string folder, string identity, string alias, bool rollback = false)
    {
        AccountStore.CheckPath(folder);
        var a = new SavedAccount { Identity = identity, Alias = alias, Files = new byte[AccountStore.Names.Length][] };
        for (int i = 0; i < a.Files.Length; i++)
        {
            var path = Path.Combine(folder, AccountStore.Names[i]);
            AccountStore.CheckPath(path);
            if (File.Exists(path)) a.Files[i] = AccountStore.ReadBounded(path);
        }
        AccountStore.Validate(a, rollback); return a;
    }
    // Only these three allowlisted files may be touched. Null restores original absence.
    internal static void Restore(string folder, SavedAccount a, Func<bool> safe, Action<int> afterWrite = null)
    {
        AccountStore.Validate(a, true);
        AccountStore.CheckPath(folder);
        Directory.CreateDirectory(folder);
        for (int i = 0; i < a.Files.Length; i++)
        {
            if (!safe()) throw new IOException();
            var path = Path.Combine(folder, AccountStore.Names[i]); AccountStore.CheckPath(path);
            if (a.Files[i] == null) File.Delete(path);
            else using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(a.Files[i], 0, a.Files[i].Length); stream.Flush(true); }
            if (afterWrite != null) afterWrite(i);
        }
    }
    internal static void Apply(AccountStore store, string folder, SavedAccount target, Func<bool> safe, Action<int> afterWrite = null, string previousIdentity = null, string evidence = "")
    {
        AccountStore.Validate(target);
        if (!safe()) throw new IOException();
        var rollback = Capture(folder, previousIdentity, "", true);
        rollback.TargetIdentity = target.Identity; rollback.Evidence = evidence;
        store.Begin(rollback);
        try { Restore(folder, target, safe, afterWrite); }
        catch
        {
            // Keep the encrypted journal if restoration is blocked or interrupted.
            Restore(folder, store.Rollback(), safe); store.Commit(); throw;
        }
    }
    internal static int[] Import(AccountStore store, string cache)
    {
        AccountStore.CheckPath(cache);
        int added = 0, skipped = 0;
        foreach (var directory in Directory.GetDirectories(cache))
        {
            try
            {
                AccountStore.CheckPath(directory);
                var id = ReadIdentity(Path.Combine(directory, "logs", "launcher_log.txt"));
                if (id == null || store.Load().Any(a => a.Identity == id)) { skipped++; continue; }
                store.Save(Capture(directory, id, NextAlias(store.Load()))); added++;
            }
            catch (Exception e) { if (!Expected(e)) throw; skipped++; }
        }
        return new[] { added, skipped };
    }
    internal static string NextAlias(IEnumerable<SavedAccount> accounts)
    { int n = 1; while (accounts.Any(a => a.Alias == "Account " + n)) n++; return "Account " + n; }
    internal static bool Expected(Exception e)
    { return e is IOException || e is UnauthorizedAccessException || e is CryptographicException || e is ArgumentException || e is System.Security.SecurityException; }
}

// A baseline from immediately before starting Ubisoft excludes historical login lines.
internal sealed class UbisoftLoginCursor
{
    private readonly byte[] baseline;
    private readonly string path;
    private readonly DateTime started;
    internal UbisoftLoginCursor(string log)
    {
        path = log; started = DateTime.UtcNow;
        baseline = File.Exists(log) ? UbisoftSession.ReadLog(log) : new byte[0];
    }
    internal string FreshIdentity()
    {
        if (!File.Exists(path)) return null;
        var bytes = UbisoftSession.ReadLog(path);
        // Find the previous tail in the current tail, including sliding large logs.
        int offset = 0;
        if (baseline.Length != 0)
        {
            int anchorLength = Math.Min(256, baseline.Length);
            int anchorStart = baseline.Length - anchorLength;
            int found = -1;
            for (int i = bytes.Length - anchorLength; i >= 0; i--)
            {
                bool equal = true;
                for (int j = 0; equal && j < anchorLength; j++) if (bytes[i + j] != baseline[anchorStart + j]) equal = false;
                if (equal) { found = i + anchorLength; break; }
            }
            if (found >= 0) offset = found;
            else if (File.GetLastWriteTimeUtc(path) < started) return null;
        }
        return UbisoftSession.Identity(Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset));
    }
}
}
