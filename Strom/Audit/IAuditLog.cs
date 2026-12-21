using System.Net;

namespace Strom;

/// <summary>A store that holds the whole audit log: besides the records of commits, those of requests and sign-ins (Audit). The engine reads the log through it, and decides who reads what.</summary>
public interface IAuditLog
{
    /// <summary>Accepts the record of a request, and returns without waiting for the disk (Audit's E3).</summary>
    void Add(RequestRecord record);

    /// <summary>The same for a sign-in.</summary>
    void Add(SignInRecord record);

    /// <summary>The log as it is now. What is added while it is read is not in it.</summary>
    ILogReader Read();
}

/// <summary>The audit log at one moment, for one thread at a time.</summary>
public interface ILogReader : IDisposable
{
    /// <summary>The records of commits, each with that of its request, and of everything else, newest first: by time, at the same time those of commits first, and then by their numbers.</summary>
    IEnumerable<LogRecord> Records(LogQuery query);

    /// <summary>What a commit changed, always in the same order.</summary>
    /// <param name="node">Only what it changed of this node.</param>
    IEnumerable<LoggedChange> Changes(long commit, Uuid? node = null);

    /// <summary>When a node was created and deleted, as far as the log says: the changes of its <c>Strom.Parent</c>, in the order of the commits.</summary>
    IReadOnlyList<(long Commit, string? Before, string? After)> Lives(Uuid node);

    /// <summary>The nodes that were deleted from directly under a node.</summary>
    IReadOnlyList<Uuid> DeletedUnder(Uuid parent);
}

/// <summary>Which records a page of the log needs.</summary>
/// <param name="RefusedOnly">Only refused requests and refused sign-ins.</param>
/// <param name="Account">If records of other accounts are returned too, the engine skips them.</param>
/// <param name="Nodes">Those that a search by node looks for. If records that concern none of them are returned too, the engine skips them. Null: too many to list, or not such a search.</param>
/// <param name="After">Where the previous page ended. Null: at the newest record.</param>
public sealed record LogQuery(DateTimeOffset? From, DateTimeOffset? To, bool RefusedOnly, Uuid? Account, IReadOnlyCollection<Uuid>? Nodes, LogPosition? After);

/// <summary>A place in the log, after which a page starts.</summary>
/// <param name="Id">The number of a commit, or of another record.</param>
/// <param name="Changes">The commit is continued after this many of its changes. 0: the record has been read as a whole.</param>
public sealed record LogPosition(DateTimeOffset Time, bool IsCommit, long Id, int Changes = 0);

/// <summary>A record as the store holds it: of a commit, or of one of the others.</summary>
/// <param name="Last">The number of the commit, or for the others that of the last commit that was stored before.</param>
/// <param name="Request">Of a commit: that of the request that made it, if it is in the log.</param>
public sealed record LogRecord(LogPosition Position, long Last, LoggedCommit? Commit = null, RequestRecord? Request = null, SignInRecord? SignIn = null, GapRecord? Gap = null);

/// <summary>The record of a commit, without its changes (P4).</summary>
public sealed record LoggedCommit(long Number, DateTimeOffset Time, Uuid? Account, bool AsServer, ActionCall? Action);

/// <summary>A request that the Gateway passed to the kernel, for the audit log (G12).</summary>
/// <param name="Id">Random. The store is told it with the commit that the request makes.</param>
/// <param name="Address">The client's IP address (G2).</param>
/// <param name="Request">The request as JSON, with every secret as <c>true</c>, and shortened to fit. Null: it did not fit even so, and only its size is recorded.</param>
/// <param name="Size">The size of the request as it arrived, in bytes.</param>
/// <param name="Why">Why it was refused, as the Gateway sends it: <c>forbidden</c>, <c>cancelled</c>, ... Null: it succeeded.</param>
/// <param name="Name">The name of the refusal's first problem.</param>
public sealed record RequestRecord(Uuid Id, DateTimeOffset Arrived, DateTimeOffset Ended, Uuid Account, IPAddress Address, string? Request, int Size, string? Why, string? Name)
{
    /// <summary>The nodes that it writes, invokes an action on, or searches the log for (Audit's E6), by which the store finds it.</summary>
    public IReadOnlyCollection<Uuid> Nodes()
    {
        using var request = RecordedRequest.Of(Request);
        return request?.Owners() ?? [];
    }
}

/// <summary>Records that were dropped while the store could not write them (Audit's E4).</summary>
/// <param name="From">When the first of them was made.</param>
/// <param name="Until">When the last of them was made.</param>
public sealed record GapRecord(DateTimeOffset From, DateTimeOffset Until, long Lost);
