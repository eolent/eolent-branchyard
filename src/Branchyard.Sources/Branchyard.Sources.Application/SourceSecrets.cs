using Eolent.Kernel.Settings;

namespace Branchyard.Sources.Application;

/// <summary>The secret columns of the Source (hub spec/settings.md section 2a): written and never read back by the API, protected under the purpose of their row.</summary>
public static class SourceSecrets
{
    /// <summary>The column of the password.</summary>
    public static readonly SecretColumn Password = new("sources", "Source", "Password", "sources_sources", "Id", true);
}
