namespace Strom;

/// <summary>Keeps the facts on disk. They are read when the server starts, and then only written.</summary>
public interface IStore
{
    /// <summary>Calls <paramref name="found"/> with each fact that is kept, in any order.</summary>
    /// <returns>The number of the last commit that was saved. 0: there was none.</returns>
    Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled);

    /// <summary>Keeps a commit as a whole or not at all, and returns when it is on disk (S3). If it throws, the commit has not happened.
    /// A commit that keeps nothing is not given to it.</summary>
    Task SaveAsync(StoredCommit commit);
}

/// <summary>A commit as the store keeps it: the facts, and for the audit log what only the kernel knows of it, so that both can be kept in one transaction.</summary>
/// <param name="Number">Greater than that of the last one. Commits of which nothing is kept have numbers too.</param>
/// <param name="Time">When it was made, by the server's clock.</param>
/// <param name="Account">Whom it was made for. Null: the server itself, such as a service, the start or forgetting a module.</param>
/// <param name="AsServer">It was made for the account as the server: seeing everything, and needing no permission (S4).</param>
/// <param name="Action">The action whose handler made it. Null: it is no action's.</param>
/// <param name="Written">Each takes the place of what there was in its cell. Those without JSON are kept too: that there is nothing is a fact.</param>
/// <param name="TakenOut">The cells whose facts are kept no longer.</param>
/// <param name="Before">What the cells of <paramref name="Written"/> and <paramref name="TakenOut"/> held before the commit, where they held something.
/// Never what may be a secret, as the audit log keeps none: a secret, or a value of a property that no loaded module declares.</param>
/// <param name="Secrets">The names of the properties among all these facts that hold secrets, or held them. Those it writes are in clear text in facts.</param>
public sealed record StoredCommit(
    long Number,
    DateTimeOffset Time,
    Uuid? Account,
    bool AsServer,
    ActionCall? Action,
    IReadOnlyList<Fact> Written,
    IReadOnlyList<Fact> TakenOut,
    IReadOnlyList<Fact> Before,
    IReadOnlySet<string> Secrets);

/// <summary>An action, by its name, and the node it was invoked on.</summary>
public sealed record ActionCall(string Name, Uuid Node);
