namespace Branchyard.Sources.Domain;

/// <summary>The kinds of code host (PRD section 3). Stored as these exact codes (ERD, Source.kind).</summary>
public static class SourceKinds
{
    /// <summary>Atlassian Bitbucket Server, the only kind in v1.</summary>
    public const string BitbucketServer = "bitbucketServer";

    /// <summary>Whether <paramref name="kind"/> is a kind this version supports.</summary>
    public static bool IsKnown(string? kind) => kind == BitbucketServer;
}

/// <summary>The authentication schemes of a source (PRD H3).</summary>
public static class AuthSchemes
{
    /// <summary>A user name and a password, the only scheme in v1.</summary>
    public const string Basic = "basic";

    /// <summary>Whether <paramref name="scheme"/> is supported in v1.</summary>
    public static bool IsKnown(string? scheme) => scheme == Basic;
}

/// <summary>The states of a source (PRD section 5).</summary>
public static class SourceStatus
{
    /// <summary>Polled.</summary>
    public const string Active = "active";

    /// <summary>Its credential was cleared (PRD S6) or never entered: not polled until one is entered.</summary>
    public const string NeedsCredential = "needsCredential";

    /// <summary>Switched off by an administrator.</summary>
    public const string Deactivated = "deactivated";
}

/// <summary>The result of the last poll of a source or a project.</summary>
public static class PollStatus
{
    /// <summary>Not polled yet.</summary>
    public const string Never = "never";

    /// <summary>The last poll succeeded.</summary>
    public const string Ok = "ok";

    /// <summary>The last poll failed.</summary>
    public const string Failed = "failed";
}

/// <summary>The states of a project.</summary>
public static class ProjectStatus
{
    /// <summary>Usable.</summary>
    public const string Active = "active";

    /// <summary>Not wanted any more; never deleted (ADR 0009).</summary>
    public const string Deactivated = "deactivated";
}

/// <summary>The states of a pull request (PRD section 5).</summary>
public static class PullRequestState
{
    /// <summary>Open at the host.</summary>
    public const string Open = "open";

    /// <summary>Merged.</summary>
    public const string Merged = "merged";

    /// <summary>Declined.</summary>
    public const string Declined = "declined";

    /// <summary>No longer listed as open and the host cannot say what became of it.</summary>
    public const string Gone = "gone";

    /// <summary>Whether <paramref name="state"/> is one of the four states.</summary>
    public static bool IsKnown(string? state) => state is Open or Merged or Declined or Gone;
}

/// <summary>The comparison keys of the ERD (section 2): lower case, trimmed, trailing slash removed, computed by the application and stored, so uniqueness does not depend on the collation of the database.</summary>
public static class ComparisonKey
{
    /// <summary>The key of <paramref name="text"/>.</summary>
    public static string Of(string text)
    {
        System.ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToLowerInvariant().TrimEnd('/');
    }
}
