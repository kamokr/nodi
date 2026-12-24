namespace Nodi;

/// <summary>Stores the facts on disk. They are read when the server starts, and after that only written.</summary>
public interface IStore
{
    /// <summary>Calls <paramref name="found"/> with each stored fact, in any order.</summary>
    /// <returns>The number of the last commit that was stored. 0: there was none.</returns>
    Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled);

    /// <summary>Stores a commit as a whole or not at all, and returns when it is on disk (S3). If it throws, the commit has not happened.
    /// A commit that stores nothing is not passed to it.</summary>
    Task SaveAsync(StoredCommit commit);
}

/// <summary>A commit as the store receives it: the facts, and for the audit log what only the kernel knows of it, so that both are stored in one transaction.</summary>
/// <param name="Number">Greater than that of the previous commit. Commits that store nothing have numbers too.</param>
/// <param name="Time">When it was made, by the server's clock.</param>
/// <param name="Account">The account it was made for. Null: the server itself, such as a service, the startup or forgetting a module.</param>
/// <param name="AsServer">It was made for the account as the server: seeing everything, and needing no permission (S4).</param>
/// <param name="Action">The action whose handler made it. Null: no action made it.</param>
/// <param name="Written">Each replaces what its cell held. Those without JSON are stored too: that a cell holds nothing is a fact.</param>
/// <param name="TakenOut">The cells whose facts are no longer stored.</param>
/// <param name="Before">What the cells of <paramref name="Written"/> and <paramref name="TakenOut"/> held before the commit, where they held something.
/// Never what may be a secret, because the audit log holds none: a secret, or a value of a property that no loaded module declares.</param>
/// <param name="Secrets">The names of the properties among all these facts that hold secrets, or held them. The facts it writes hold them in clear text.</param>
/// <param name="Files">The names of the properties among all these facts that hold files, or held them. A store that holds files (<see cref="IFileStore"/>) keeps with each fact which file it names, because it has to know that also while the module that declares the property is not loaded.</param>
/// <param name="Request">The id of the audit log's record of the request that made it (Audit's E5). Null: none was given.</param>
public sealed record StoredCommit(
    long Number,
    DateTimeOffset Time,
    Uuid? Account,
    bool AsServer,
    ActionCall? Action,
    IReadOnlyList<Fact> Written,
    IReadOnlyList<Fact> TakenOut,
    IReadOnlyList<Fact> Before,
    IReadOnlySet<string> Secrets,
    IReadOnlySet<string> Files,
    Uuid? Request = null);

/// <summary>An action, by its name, and the node it was invoked on.</summary>
public sealed record ActionCall(string Name, Uuid Node);
