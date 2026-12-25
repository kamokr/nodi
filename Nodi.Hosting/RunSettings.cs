namespace Nodi;

/// <summary>The settings of a server that <see cref="NodiHosting.AddNodi"/> adds to an application.</summary>
public sealed record RunSettings
{
    /// <summary>The path of the database, which is the store's file (H1).</summary>
    public required string Database { get; init; }

    /// <summary>The path of the key file (H1). Either this or <see cref="Keys"/> is set.</summary>
    public string? KeyFile { get; init; }

    /// <summary>The server's 256-bit keys, newest first, for a program that stores them somewhere other than in a key file.</summary>
    public IReadOnlyList<byte[]>? Keys { get; init; }

    /// <summary>Where the server makes its backups, and when (H9). Null: it makes none.</summary>
    public required BackupSettings? Backups { get; init; }

    /// <summary>How long the audit log retains its records (Audit's E10). Null: forever.</summary>
    public TimeSpan? AuditRetention { get; init; } = TimeSpan.FromDays(90);

    /// <summary>The names of the modules without which the server may start if they do not fit (H3).</summary>
    public IReadOnlyCollection<string> StartWithout { get; init; } = [];

    /// <summary>The server replaces its <c>TokenKey</c> with that of the store (L4), and stores each record before it passes it to <c>Recorded</c>, as it does with those of the <see cref="Gateway"/>.</summary>
    public SignInSettings SignIn { get; init; } = new();

    /// <summary>The Gateway's settings, such as trusted proxies and limits (G2, G10).</summary>
    public GatewaySettings Gateway { get; init; } = new();

    /// <summary>The limits on uploads for each account, and how long an unused file is there (Files' B4).</summary>
    public FileSettings Files { get; init; } = new();

    /// <inheritdoc cref="Server.Time"/>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <inheritdoc cref="Server.LogLength"/>
    public int LogLength { get; init; } = 100_000;

    /// <exception cref="ArgumentException">The settings contradict each other, or the key file is where a copy of the database or of the backups would include it (H1).</exception>
    internal void Check()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Database);
        if (KeyFile is null == Keys is null)
            throw new ArgumentException("Either KeyFile or Keys has to be set, and not both.");
        if (AuditRetention is { } retention)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero, nameof(AuditRetention));
        if (Backups is { } backups)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(backups.Folder);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(backups.Every, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfLessThan(backups.Retained, 1);
        }
        if (KeyFile is null)
            return;
        if (IsUnder(KeyFile, Path.GetDirectoryName(Path.GetFullPath(Database))!))
            throw new ArgumentException($"The key file {KeyFile} is in the folder of the database, so a copy of that folder would contain the keys with the secrets that they seal.");
        if (Backups is not null && IsUnder(KeyFile, Backups.Folder))
            throw new ArgumentException($"The key file {KeyFile} is in the folder of the backups, so a copy of that folder would contain the keys with the secrets that they seal.");
    }

    private static bool IsUnder(string file, string folder)
    {
        var top = Path.GetFullPath(folder);
        return Path.GetFullPath(file).StartsWith(Path.EndsInDirectorySeparator(top) ? top : top + Path.DirectorySeparatorChar,
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>When the server makes backups (H9).</summary>
/// <param name="Folder">Where it makes them. The folder has to exist, and belongs to this server alone.</param>
public sealed record BackupSettings(string Folder)
{
    /// <summary>The server makes a backup when the newest one is this old.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromHours(24);

    /// <summary>How many backups remain after each new one: the newest.</summary>
    public int Retained { get; init; } = 7;
}
