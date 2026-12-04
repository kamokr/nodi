namespace Strom;

/// <summary>Keeps the facts on disk. They are read when the server starts, and then only written.</summary>
public interface IStore
{
    /// <summary>Calls <paramref name="found"/> with each fact that is kept, in any order.</summary>
    /// <returns>The number of the last commit that was saved. 0: there was none.</returns>
    Task<long> LoadAsync(Action<Fact> found, CancellationToken cancelled);

    /// <summary>Keeps a commit as a whole or not at all, and returns when it is on disk (S3). If it throws, the commit has not happened.</summary>
    Task SaveAsync(StoredCommit commit);
}

/// <param name="Number">Greater than that of the last one. Commits of which nothing is kept have numbers too.</param>
/// <param name="Written">Each takes the place of what there was in its cell. Those without JSON are kept too: that there is nothing is a fact.</param>
/// <param name="TakenOut">The cells whose facts are kept no longer.</param>
public sealed record StoredCommit(long Number, IReadOnlyList<Fact> Written, IReadOnlyList<Fact> TakenOut);
