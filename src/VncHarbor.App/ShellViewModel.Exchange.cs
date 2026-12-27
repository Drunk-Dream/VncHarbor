using System.IO;
using System.Globalization;
using System.Security;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

internal sealed partial class ShellViewModel
{
    public bool CanExchange => repository is JsonConnectionRepository && !readOnly;
    public IReadOnlyList<ConnectionProfile> ExportableConnections => catalogue.Connections.ToArray();

    /// <summary>Encode only the explicitly selected stable IDs. Ordinary export never calls the vault.</summary>
    public byte[] ExportConnections(IEnumerable<Guid> ids, SecureString? passphrase = null)
    {
        if (!CanExchange || repository is not JsonConnectionRepository json)
            throw new InvalidOperationException("Exchange unavailable.");
        var selectedIds = ids.ToHashSet();
        var selectedProfiles = catalogue.Connections.Where(c => selectedIds.Contains(c.Id)).ToArray();
        if (selectedProfiles.Length == 0 || selectedProfiles.Length != selectedIds.Count)
            throw new InvalidDataException("Invalid export selection.");
        return ConnectionExchange.Write(catalogue, selectedProfiles, passphrase,
            passphrase is null ? null : json.ReadPasswordForExport);
    }

    public ImportPlan PlanImport(ExchangeDocument document)
    {
        if (!CanExchange) throw new InvalidOperationException("Exchange unavailable.");
        return new ImportPlan(this, catalogue, document);
    }

    /// <summary>Resolve every conflict explicitly and commit all additions together.
    /// The caller owns the document and its secrets until completion.</summary>
    public MainMessage? CommitImport(ImportPlan plan, IReadOnlyDictionary<int, string?> resolutions, out int importedCount)
    {
        importedCount = 0;
        if (!CanExchange || repository is not JsonConnectionRepository json)
            return new MainMessage("Main_ImportUnavailable");
        if (!ReferenceEquals(plan.Owner, this) || !ReferenceEquals(plan.Baseline, catalogue))
            return new MainMessage("Main_ImportStale");
        if (!plan.ValidateResolutions(resolutions))
            return new MainMessage("Main_ImportInvalidNames");

        var groups = catalogue.Groups.ToList();
        var profiles = catalogue.Connections.ToList();
        var groupsByName = groups.ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var existingProfileIds = profiles.Select(c => c.Id).ToHashSet();
        var existingGroupIds = groups.Select(g => g.Id).ToHashSet();
        var existingRevisions = profiles.Where(c => c.CredentialId.HasValue).Select(c => c.CredentialId!.Value).ToHashSet();
        var secrets = new Dictionary<Guid, SecureString>();
        int count = 0;
        for (int i = 0; i < plan.Document.Connections.Count; i++)
        {
            var source = plan.Document.Connections[i];
            string? name = resolutions.TryGetValue(i, out var edit) ? edit : source.Name;
            if (name is null) continue;
            Guid? groupId = null;
            if (source.Group is { } groupName)
            {
                if (!groupsByName.TryGetValue(groupName, out var group))
                {
                    group = new ConnectionGroup(FreshId(existingGroupIds), groupName);
                    groupsByName.Add(group.Name, group);
                    groups.Add(group);
                }
                groupId = group.Id;
            }
            var id = FreshId(existingProfileIds);
            var secret = source.Password;
            var profile = new ConnectionProfile(id, name, source.Host, source.Port, groupId,
                source.IsFavorite, source.Username, source.Quality, source.Compression, source.ViewOnly,
                CredentialId: secret is null ? null : FreshId(existingRevisions), RememberPassword: secret is not null);
            profiles.Add(profile);
            if (secret is not null) secrets.Add(id, secret);
            count++;
        }
        if (count == 0) return null;
        var next = catalogue with { Groups = groups.ToArray(), Connections = profiles.ToArray() };
        if (next.ValidationIssue() is { } invalid) return MainMessage.Validation(invalid);

        try { json.Import(next, secrets); }
        catch (CredentialSaveException ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Failed, ex);
            readOnly = ex.ReloadRequired;
            RefreshBatchState();
            return json.CleanupPending && !readOnly
                ? new MainMessage("Main_SaveCleanup", CleanupWarning)
                : new MainMessage(ex.ReloadRequired ? "Main_SaveUnconfirmed" : "Main_CredentialUpdateFailed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Failed, ex);
            return json.CleanupPending ? new MainMessage("Main_SaveCleanup", CleanupWarning) : new MainMessage("Main_SaveFailed");
        }

        catalogue = next;
        importedCount = count;
        diagnostics?.WriteOutcome(json.CleanupPending ? DiagnosticLevel.Warning : DiagnosticLevel.Info,
            DiagnosticEvent.ConnectionWrite, json.CleanupPending ? DiagnosticStatus.Unavailable : DiagnosticStatus.Succeeded);
        ShowNotice(json.CleanupPending ? CleanupWarning : null);
        Rebuild();
        return null;
    }

    private static Guid FreshId(HashSet<Guid> used)
    {
        Guid value;
        do { value = Guid.NewGuid(); } while (!used.Add(value));
        return value;
    }
}

internal sealed record ImportConflict(int Index, string OriginalName, string SuggestedName);

/// <summary>Only conflict rows need decisions. Stable row indices are independent
/// of display names and no profile or credential ID is allocated during planning.</summary>
internal sealed class ImportPlan
{
    internal ShellViewModel Owner { get; }
    internal Catalogue Baseline { get; }
    internal ExchangeDocument Document { get; }
    public IReadOnlyList<ImportConflict> Conflicts { get; }
    public IReadOnlyCollection<string> OccupiedNames { get; }

    internal ImportPlan(ShellViewModel owner, Catalogue baseline, ExchangeDocument document)
    {
        Owner = owner;
        Baseline = baseline;
        Document = document;
        var occupied = baseline.Connections.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var collisions = new List<(int Index, string Name)>();
        for (int i = 0; i < document.Connections.Count; i++)
        {
            var name = document.Connections[i].Name;
            if (!occupied.Add(name)) collisions.Add((i, name));
        }
        OccupiedNames = Array.AsReadOnly(occupied.ToArray());
        var suggestions = new HashSet<string>(occupied, StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<ImportConflict>();
        var nextSuffix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (index, name) in collisions)
        {
            int suffix = nextSuffix.GetValueOrDefault(name, 2);
            string candidate;
            do
            {
                var ending = " (" + (suffix++).ToString(CultureInfo.InvariantCulture) + ")";
                int length = Math.Min(name.Length, ConnectionExchange.MaximumTextLength - ending.Length);
                if (length < name.Length && char.IsHighSurrogate(name[length - 1])) length--;
                candidate = name[..length].TrimEnd() + ending;
            } while (!suggestions.Add(candidate));
            nextSuffix[name] = suffix;
            conflicts.Add(new(index, name, candidate));
        }
        Conflicts = conflicts.AsReadOnly();
    }

    public bool ValidateResolutions(IReadOnlyDictionary<int, string?> resolutions)
    {
        if (!Conflicts.Select(c => c.Index).ToHashSet().SetEquals(resolutions.Keys)) return false;
        var names = new HashSet<string>(OccupiedNames, StringComparer.OrdinalIgnoreCase);
        foreach (var name in resolutions.Values)
            if (name is not null && (!ConnectionExchange.IsValidName(name) || !names.Add(name))) return false;
        return true;
    }
}
