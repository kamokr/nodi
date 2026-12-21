namespace Strom;

public sealed partial class Engine
{
    /// <summary>Reads a page of the audit log, newest entries first: about the nodes on which an account holds <see cref="Core.Audit"/>, or everything for the server (Audit's E6 and E9).</summary>
    /// <param name="account">Null: for the server.</param>
    /// <param name="after">Where the previous page ended. Null: the first page.</param>
    /// <returns>The page, and where the next one starts, or null if there is nothing more. A page can hold fewer entries than the search asks for, or none, although there is more.</returns>
    /// <exception cref="Refused">The account holds the permission on no node, or the store does not hold a log.</exception>
    public Task<(LogPage Page, LogPosition? Next)> ReadLogAsync(Uuid? account, LogSearch search, LogPosition? after = null, CancellationToken cancelled = default) => Task.Run(() =>
    {
        var (world, access) = Look(account);   // before the log is opened, which then has every commit of this world
        if (access is not null && !access.HoldsSomewhere(Core.Audit))
            throw new Refused(Refusals.MayNotReadLog());
        using var log = (_store as IAuditLog ?? throw new Refused(Refusals.NoLog())).Read();
        return new LogReading(Schema, world, access, log, search).Page(after, Time.GetUtcNow() - _auditRetention, cancelled);
    }, cancelled);
}
