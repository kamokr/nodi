namespace Nodi;

/// <summary>The limits on uploads for each account, and how long an unused file is there (Files' B4). A server does not need to change them.</summary>
public sealed record FileSettings
{
    /// <summary>How many files an account uploads at the same time.</summary>
    public int Uploads { get; init; } = 4;

    /// <summary>How many unused files an account has, including those that it is uploading.</summary>
    public int UnusedFiles { get; init; } = 1_000;

    /// <summary>How large the unused files of an account are together, in bytes. An upload counts with its whole size as soon as it starts.</summary>
    public long UnusedBytes { get; init; } = 1L << 30;

    /// <summary>How long after its upload an unused file is deleted.</summary>
    public TimeSpan UnusedLifetime { get; init; } = TimeSpan.FromHours(1);
}
