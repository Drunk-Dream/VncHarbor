using VncHarbor.Core;

namespace VncHarbor.App.Localization;

/// <summary>A presentation message carries a stable resource key and data, never translated text as identity.</summary>
internal sealed record MainMessage(string Key, params object[] Arguments)
{
    public string Render() => Arguments.Length == 0 ? Loc.Get(Key) : Loc.Format(Key,
        Arguments.Select(arg => arg is MainMessage message ? message.Render() : arg).ToArray());

    public static MainMessage Validation(CatalogueValidationIssue issue) => new(issue switch
    {
        CatalogueValidationIssue.MissingData => "Main_MissingCatalogue",
        CatalogueValidationIssue.InvalidGroupId => "Main_InvalidGroupId",
        CatalogueValidationIssue.GroupNameRequired => "Main_EnterGroup",
        CatalogueValidationIssue.GroupNameReservedOrInUse => "Main_GroupInUse",
        CatalogueValidationIssue.InvalidConnectionId => "Main_InvalidConnectionId",
        CatalogueValidationIssue.ConnectionNameRequired => "Main_EnterName",
        CatalogueValidationIssue.ConnectionNameInUse => "Main_NameInUse",
        CatalogueValidationIssue.InvalidHost => "Main_BadAddress",
        CatalogueValidationIssue.InvalidPort => "Main_BadPort",
        CatalogueValidationIssue.UnknownGroup => "Main_UnknownGroup",
        CatalogueValidationIssue.InvalidAdvancedSettings => "Main_BadAdvanced",
        CatalogueValidationIssue.InvalidCredentialReference => "Main_BadCredential",
        _ => throw new ArgumentOutOfRangeException(nameof(issue))
    });

    public static MainMessage Recovery(CatalogueRecovery recovery) => new(recovery switch
    {
        CatalogueRecovery.DamagedWithBackup => "Main_DamagedCatalogue",
        CatalogueRecovery.DamagedWithoutBackup => "Main_UnreadableCatalogue",
        CatalogueRecovery.MissingWithBackup => "Main_MissingBackup",
        _ => throw new ArgumentOutOfRangeException(nameof(recovery))
    });
}
