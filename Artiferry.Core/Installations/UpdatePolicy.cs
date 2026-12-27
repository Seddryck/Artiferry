namespace Artiferry.Core;

/// <summary>Limits the target versions considered for an installed artifact.</summary>
public enum UpdatePolicy
{
    /// <summary>Allow any major version. This is the default.</summary>
    Major,

    /// <summary>Stay within the installed major version.</summary>
    Minor,

    /// <summary>Stay within the installed major and minor version.</summary>
    Patch,

    /// <summary>Keep the exact installed version.</summary>
    Pinned,
}
