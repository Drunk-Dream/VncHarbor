using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Real Windows vault and catalogue exchange integration using only isolated synthetic profiles.</summary>
internal static class ConnectionExchangeSmoke
{
    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-exchange-");
        var vault = new ProbeVault();
        string sourceDir = Directory.CreateDirectory(Path.Combine(folder.FullName, "source")).FullName;
        string targetDir = Directory.CreateDirectory(Path.Combine(folder.FullName, "target")).FullName;
        string failureDir = Directory.CreateDirectory(Path.Combine(folder.FullName, "failure")).FullName;
        var atlasSeed = Guid.NewGuid().ToString("N") + "界";
        var irisSeed = Guid.NewGuid().ToString("N") + "文";
        var originalSeed = Guid.NewGuid().ToString("N");
        using var passphrase = Secret(Guid.NewGuid().ToString("N"));
        using var wrongPassphrase = Secret(Guid.NewGuid().ToString("N"));

        ShellViewModel Open(string directory) => new(new JsonConnectionRepository(directory, vault));
        static ConnectionProfile Profile(ShellViewModel model, string name) => model.ExportableConnections.Single(c => c.Name == name);
        static byte[] Disk(string directory) => File.ReadAllBytes(Path.Combine(directory, "connections.json"));
        static void Unchanged(byte[] before, string directory) =>
            Require(before.AsSpan().SequenceEqual(Disk(directory)), "Failed or canceled import changed catalogue bytes.");
        static void Add(ShellViewModel model, ConnectionProfile profile, string? password = null)
        {
            using var secret = password is null ? null : Secret(password);
            Require(model.SaveConnection(profile, secret) is null, "Could not seed exchange fixture.");
        }
        static Dictionary<int, string?> Suggestions(ImportPlan plan) =>
            plan.Conflicts.ToDictionary(c => c.Index, c => (string?)c.SuggestedName);

        try
        {
            var source = Open(sourceDir);
            var lab = new ConnectionGroup(Guid.NewGuid(), "Lab");
            Require(source.SaveGroup(lab) is null, "Source group seed failed.");
            Add(source, new ConnectionProfile(Guid.NewGuid(), "Atlas", "atlas.example", 6001,
                lab.Id, true, "operator", 8, 2, true, RememberPassword: true), atlasSeed);
            Add(source, new ConnectionProfile(Guid.NewGuid(), "Iris", "atlas.example", 6001,
                lab.Id, RememberPassword: true), irisSeed);
            Add(source, new ConnectionProfile(Guid.NewGuid(), "Atlas (2)", "plain.example"));
            var atlas = Profile(source, "Atlas");
            var iris = Profile(source, "Iris");
            var plain = Profile(source, "Atlas (2)");
            var sourceBytes = Disk(sourceDir);
            int reads = vault.Reads;
            var subset = source.ExportConnections([plain.Id]);
            using (var selected = ConnectionExchange.Read(subset))
                Require(selected.Connections.Count == 1 && selected.Connections[0].Name == plain.Name &&
                    selected.Connections[0].Password is null, "Selected export did not contain exactly the requested profile.");
            var standard = source.ExportConnections(source.ExportableConnections.Select(c => c.Id));
            using var ordinary = ConnectionExchange.Read(standard);
            Require(vault.Reads == reads && ordinary.Connections.Count == 3 &&
                ordinary.Connections.All(c => c.Password is null), "Standard export read or carried saved credentials.");
            var text = Encoding.UTF8.GetString(standard);
            Require(!text.Contains(atlas.Id.ToString(), StringComparison.OrdinalIgnoreCase) &&
                !text.Contains(atlas.CredentialId!.Value.ToString(), StringComparison.OrdinalIgnoreCase) &&
                !text.Contains(atlasSeed, StringComparison.Ordinal) && !text.Contains(irisSeed, StringComparison.Ordinal),
                "Standard exchange exposed local identity or credential data.");

            var target = Open(targetDir);
            var reusedGroup = new ConnectionGroup(Guid.NewGuid(), "LAB");
            Require(target.SaveGroup(reusedGroup) is null, "Destination group seed failed.");
            Add(target, new ConnectionProfile(Guid.NewGuid(), "Atlas", "keep.example", GroupId: reusedGroup.Id,
                RememberPassword: true), originalSeed);
            Add(target, new ConnectionProfile(Guid.NewGuid(), "Iris", "keep-plain.example"));
            var existing = Profile(target, "Atlas");
            var before = Disk(targetDir);
            int writes = vault.Writes;
            var plan = target.PlanImport(ordinary);
            Require(plan.Conflicts.Count == 2 &&
                plan.Conflicts.Single(c => c.OriginalName == "Atlas").SuggestedName == "Atlas (3)" &&
                plan.OccupiedNames.Contains("Atlas (2)"), "Conflict suggestions collide with free incoming names.");
            var invalid = Suggestions(plan);
            invalid[plan.Conflicts[0].Index] = "ATLAS (2)";
            Require(!plan.ValidateResolutions(invalid) &&
                target.CommitImport(plan, invalid, out int badCount) is not null && badCount == 0,
                "Duplicate edited name was accepted.");
            Require(target.CommitImport(plan, new Dictionary<int,string?>(), out int unresolved) is not null && unresolved == 0,
                "Unresolved conflicts were silently imported.");
            Unchanged(before, targetDir);
            Require(vault.Writes == writes, "Planning, cancellation or invalid resolution touched the vault.");

            // A stale plan cannot overwrite subsequent catalogue edits.
            Add(target, new ConnectionProfile(Guid.NewGuid(), "Later", "later.example"));
            var changed = Disk(targetDir);
            Require(target.CommitImport(plan, Suggestions(plan), out int stale) is not null && stale == 0,
                "A stale conflict plan was accepted.");
            Unchanged(changed, targetDir);

            plan = target.PlanImport(ordinary);
            var choices = Suggestions(plan);
            choices[plan.Conflicts.Single(c => c.OriginalName == "Atlas").Index] = "Edited Atlas";
            choices[plan.Conflicts.Single(c => c.OriginalName == "Iris").Index] = null;
            Require(target.CommitImport(plan, choices, out int ordinaryCount) is null && ordinaryCount == 2,
                "Resolved ordinary import failed.");
            var imported = Profile(target, "Edited Atlas");
            Require(imported.Id != atlas.Id && imported.CredentialId is null && !imported.RememberPassword &&
                imported.GroupId == reusedGroup.Id && imported.Host == atlas.Host && imported.Port == atlas.Port &&
                imported.IsFavorite && imported.Username == atlas.Username && imported.Quality == atlas.Quality &&
                imported.Compression == atlas.Compression && imported.ViewOnly == atlas.ViewOnly &&
                imported.LastConnected is null && imported.ThumbnailTime is null &&
                target.Groups.Count == 1 && Profile(target,"Iris").Host == "keep-plain.example" &&
                Profile(target,"Atlas") == existing && vault.Writes == writes,
                "Ordinary import changed existing data or failed field/group/identity preservation.");
            Check(vault.Inner, existing, originalSeed);

            // All rows now conflict; explicit skips are a successful no-write operation.
            using (var same = ConnectionExchange.Read(target.ExportConnections([imported.Id])))
            {
                var skip = target.PlanImport(same);
                before = Disk(targetDir);
                Require(skip.Conflicts.Count == 1 && target.CommitImport(skip,
                    new Dictionary<int,string?> { [skip.Conflicts[0].Index] = null }, out int skipped) is null && skipped == 0,
                    "Explicit all-skip resolution was not a no-op.");
                Unchanged(before, targetDir);
            }

            reads = vault.Reads;
            var encrypted = source.ExportConnections([atlas.Id, iris.Id], passphrase);
            Require(vault.Reads - reads == 2 && ConnectionExchange.IsEncrypted(encrypted),
                "Password-enabled export did not read precisely the selected remembered profiles.");
            var encryptedText = Encoding.UTF8.GetString(encrypted);
            Require(!encryptedText.Contains("atlas.example", StringComparison.Ordinal) &&
                !encryptedText.Contains(atlasSeed, StringComparison.Ordinal) && !encryptedText.Contains(irisSeed, StringComparison.Ordinal),
                "Encrypted export exposed payload metadata or password.");
            before = Disk(targetDir);
            try
            {
                using var denied = ConnectionExchange.Read(encrypted, wrongPassphrase);
                throw new InvalidOperationException("Wrong passphrase was accepted.");
            }
            catch (CryptographicException) { }
            Unchanged(before, targetDir);
            Require(vault.Writes == writes, "Wrong passphrase touched credential storage.");
            using var protectedDocument = ConnectionExchange.Read(encrypted, passphrase);
            var secured = target.PlanImport(protectedDocument);
            var names = Suggestions(secured);
            names[secured.Conflicts.Single(c => c.OriginalName == "Atlas").Index] = "Secure Atlas";
            names[secured.Conflicts.Single(c => c.OriginalName == "Iris").Index] = "Secure Iris";
            Require(target.CommitImport(secured, names, out int secureCount) is null && secureCount == 2,
                "Password-enabled import did not commit both profiles.");
            target = Open(targetDir);
            var secureA = Profile(target, "Secure Atlas");
            var secureB = Profile(target, "Secure Iris");
            Require(secureA.Id != atlas.Id && secureB.Id != iris.Id && secureA.CredentialId != atlas.CredentialId &&
                secureB.CredentialId != iris.CredentialId && secureA.CredentialId != secureB.CredentialId &&
                secureA.RememberPassword && secureB.RememberPassword && Profile(target,"Atlas") == existing,
                "Imported credentials were not fresh or existing profiles changed.");
            Check(vault.Inner, secureA, atlasSeed);
            Check(vault.Inner, secureB, irisSeed);
            Check(vault.Inner, existing, originalSeed);
            Check(vault.Inner, atlas, atlasSeed);
            Check(vault.Inner, iris, irisSeed);
            Unchanged(sourceBytes, sourceDir);

            // Fail the second actual staged vault write *after* writing, ensuring both
            // staged revisions are cleaned and no first profile is partially committed.
            var failure = Open(failureDir);
            Add(failure, new ConnectionProfile(Guid.NewGuid(), "Existing", "keep.example", RememberPassword: true), originalSeed);
            var keep = Profile(failure, "Existing");
            before = Disk(failureDir);
            var failedPlan = failure.PlanImport(protectedDocument);
            int attempted = vault.Attempted.Count;
            vault.FailAfterWrite = vault.Writes + 2;
            Require(failure.CommitImport(failedPlan, Suggestions(failedPlan), out int failedCount) is not null && failedCount == 0,
                "Partial credential failure was reported as successful.");
            vault.FailAfterWrite = null;
            Unchanged(before, failureDir);
            Require(failure.ExportableConnections.Count == 1 && vault.Attempted.Count == attempted + 2,
                "Credential failure partially changed the in-memory catalogue.");
            foreach (var staged in vault.Attempted.Skip(attempted)) Check(vault.Inner, staged, null);
            Require(!File.Exists(Path.Combine(failureDir, "connections.json.credential-pending")), "Rollback left an unnecessary marker.");
            Check(vault.Inner, keep, originalSeed);

            // Block atomic replacement at the backup target after both new credentials
            // have been staged; their actual vault entries must again be removed.
            var backup = Path.Combine(failureDir, "connections.json.bak");
            Directory.CreateDirectory(backup);
            attempted = vault.Attempted.Count;
            try
            {
                Require(failure.CommitImport(failedPlan, Suggestions(failedPlan), out failedCount) is not null && failedCount == 0,
                    "Blocked catalogue publish was reported as successful.");
                Unchanged(before, failureDir);
                Require(vault.Attempted.Count == attempted + 2 && failure.ExportableConnections.Count == 1,
                    "Publication failure did not exercise both staged credentials or left a partial catalogue.");
                foreach (var staged in vault.Attempted.Skip(attempted)) Check(vault.Inner, staged, null);
                Check(vault.Inner, keep, originalSeed);
            }
            finally { Directory.Delete(backup); }
            Require(failure.CommitImport(failedPlan, Suggestions(failedPlan), out int retried) is null && retried == 2,
                "Rolled-back import could not retry atomically.");
            foreach (var directory in new[] { sourceDir, targetDir, failureDir })
                foreach (var file in Directory.GetFiles(directory, "connections.json*"))
                {
                    var value = File.ReadAllText(file);
                    Require(!value.Contains(atlasSeed, StringComparison.Ordinal) &&
                            !value.Contains(irisSeed, StringComparison.Ordinal) &&
                            !value.Contains(originalSeed, StringComparison.Ordinal),
                        "Secret material leaked into catalogue, backup or recovery marker.");
                }
            Console.WriteLine("Connection exchange smoke passed: selected/plain export without vault read, conflict resolution/skip/stale plan, encrypted import with fresh real vault entries, rollback after second write/publication failure and retry.");
        }
        finally
        {
            bool failed = false;
            foreach (var staged in vault.Attempted)
            {
                try { vault.Inner.DeletePassword(staged.Id, staged.CredentialId!.Value); }
                catch (Exception) { failed = true; }
            }
            folder.Delete(recursive: true);
            if (failed) throw new InvalidOperationException("Synthetic exchange credential cleanup failed.");
        }
    }

    private static SecureString Secret(string value)
    {
        var secret = new SecureString();
        foreach (var c in value) secret.AppendChar(c);
        secret.MakeReadOnly();
        return secret;
    }

    private static void Check(WindowsCredentialStore vault, ConnectionProfile profile, string? expected)
    {
        using var read = vault.ReadPassword(profile);
        if (expected is null)
        {
            Require(read is null, "Staged exchange credential survived rollback.");
            return;
        }
        Require(read is not null && read.Length == expected.Length, "Unexpected exchange credential state.");
        var buffer = Marshal.SecureStringToBSTR(read!);
        try
        {
            for (int i = 0; i < expected.Length; i++)
                Require((char)Marshal.ReadInt16(buffer, i * sizeof(char)) == expected[i], "Exchange credential content mismatch.");
        }
        finally { Marshal.ZeroFreeBSTR(buffer); }
    }

    private sealed class ProbeVault : ICredentialStore
    {
        public WindowsCredentialStore Inner { get; } = new();
        public List<ConnectionProfile> Attempted { get; } = [];
        public int Reads, Writes;
        public int? FailAfterWrite;
        public SecureString? ReadPassword(ConnectionProfile profile) { Reads++; return Inner.ReadPassword(profile); }
        public void SavePassword(ConnectionProfile profile, SecureString replacement)
        {
            Writes++;
            Attempted.Add(profile);
            Inner.SavePassword(profile, replacement);
            if (Writes == FailAfterWrite) throw new IOException("Synthetic vault write failure.");
        }
        public void DeletePassword(Guid connectionId, Guid credentialId) => Inner.DeletePassword(connectionId, credentialId);
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
