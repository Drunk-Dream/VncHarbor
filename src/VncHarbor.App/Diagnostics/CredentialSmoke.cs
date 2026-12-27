using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using VncHarbor.Core;

namespace VncHarbor.App;

internal static class CredentialSmoke
{
    public static void Run()
    {
        var vault = new WindowsCredentialStore();
        var folder = Directory.CreateTempSubdirectory("VncHarbor-vault-");
        var a = new ConnectionProfile(Guid.NewGuid(), "A", "a.example", CredentialId: Guid.NewGuid(), RememberPassword: true);
        var b = a with { Id = Guid.NewGuid(), Name = "B", CredentialId = Guid.NewGuid() };
        var next = a with { CredentialId = Guid.NewGuid(), Port = 6001 };
        var targets = new[] { a, b, next };
        var seeds = targets.Select(_ => Guid.NewGuid().ToString("N")).ToArray();

        void Save(JsonConnectionRepository repo, Catalogue data, int index)
        {
            using var password = new SecureString();
            foreach (var c in seeds[index]) password.AppendChar(c);
            password.AppendChar('界');
            repo.Save(data, password);
            foreach (var file in folder.GetFiles("connections.json*"))
            {
                var json = File.ReadAllText(file.FullName);
                if (seeds.Any(seed => json.Contains(seed, StringComparison.Ordinal)))
                    throw new InvalidOperationException("Unexpected credential material in catalogue files.");
            }
        }

        void Check(ConnectionProfile profile, int? expected)
        {
            using var value = vault.ReadPassword(profile);
            if (expected is null && value is null) return;
            if (value is null || expected is null || value.Length != seeds[expected.Value].Length + 1)
                throw new InvalidOperationException("Unexpected saved password state.");
            var buffer = Marshal.SecureStringToBSTR(value);
            try
            {
                var seed = seeds[expected.Value];
                for (int i = 0; i <= seed.Length; i++)
                    if ((char)Marshal.ReadInt16(buffer, i * sizeof(char)) != (i == seed.Length ? '界' : seed[i]))
                        throw new InvalidOperationException("Credential isolation check failed.");
            }
            finally { Marshal.ZeroFreeBSTR(buffer); }
        }

        try
        {
            var repo = new JsonConnectionRepository(folder.FullName, vault);
            var data = repo.Load().WithConnection(a);
            Check(a, null);
            Save(repo, data, 0);
            data = data.WithConnection(b);
            Save(repo, data, 1);
            if (!File.Exists(Path.Combine(folder.FullName, "connections.json.bak")))
                throw new InvalidOperationException("Missing catalogue backup.");
            Check(a, 0);
            Check(b, 1);
            Check(a with { CredentialId = b.CredentialId }, null);
            Check(a with { Username = "changed" }, null);
            Check(a with { Host = "changed.example" }, null);
            Check(a with { RememberPassword = false }, null);

            repo = new JsonConnectionRepository(folder.FullName, vault);
            data = repo.Load().WithConnection(next);
            Save(repo, data, 2);
            Check(a, null);
            Check(next, 2);
            Check(next with { Port = a.Port }, null);
            Check(b, 1);

            repo.Save(data.WithConnection(next with { RememberPassword = false, CredentialId = null }));
            Check(next, null);
            Check(b, 1);
            repo.Save(Catalogue.Empty);
            Check(b, null);
        }
        finally
        {
            bool failed = false;
            foreach (var profile in targets)
            {
                try { vault.DeletePassword(profile.Id, profile.CredentialId!.Value); }
                catch (Exception) { failed = true; }
            }
            folder.Delete(recursive: true);
            if (failed) throw new InvalidOperationException("Synthetic credential cleanup failed.");
        }
        Console.WriteLine("Windows Credential Manager isolation, Unicode round trip, replacement, clear, deletion, JSON and backup checks passed.");
        ConnectionExchangeSmoke.Run();
    }
}
