using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Strom;

/// <summary>The records of requests and sign-ins, which are written in batches (Audit's E3 and E4), and the deletion of old records (E10).</summary>
public sealed partial class SqliteStore
{
    /// <summary>E3 and E10: the largest number of records in a transaction that writes them, and of rows in one that deletes them.</summary>
    private const int Most = 100;

    /// <summary>E4: what the records that are waiting may take in memory.</summary>
    internal const long MostWaitingBytes = 64L << 20;

    /// <summary>E3: how long a record waits at most, unless the disk fails.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly Lock _recordsLock = new();   // for the fields below; never held while the disk is used
    private readonly Queue<Waiting> _waiting = new();
    private long _waitingBytes, _lastRecord;
    private GapRecord? _gap;                      // records that have been dropped, and that the log does not show yet
    private bool _isWriting, _hasFailed;

    /// <summary>How many commits are being stored or waiting for the store.</summary>
    private int _saving;

    /// <summary>Called when records of requests and sign-ins cannot be written and wait in memory, with the reason, and when they can be written again, with null.</summary>
    public Action<Exception?>? RecordsWaiting { get; set; }

    /// <summary>Called when records of requests and sign-ins have been dropped: once the log shows the gap, or when the store closes without having written them.</summary>
    public Action<GapRecord>? RecordsDropped { get; set; }

    /// <inheritdoc/>
    public void Add(RequestRecord record) => Add(record, record.Ended, 2 * (record.Request?.Length ?? 0));

    /// <inheritdoc/>
    public void Add(SignInRecord record) => Add(record, record.Time, 0);

    /// <param name="size">What it takes in memory, besides a little for every record.</param>
    private void Add(object record, DateTimeOffset time, int size)
    {
        size += 500;
        lock (_recordsLock)
        {
            if (_waitingBytes + size > MostWaitingBytes)
            {
                _gap = _gap is { } gap ? gap with { Until = time, Lost = gap.Lost + 1 } : new(time, time, 1);
                return;
            }
            Enqueue(record, time, size);
            if (_isWriting)
                return;
            _isWriting = true;
        }
        _ = WriteRecordsAsync();
    }

    /// <summary>Under the lock.</summary>
    private void Enqueue(object record, DateTimeOffset time, int size)
    {
        _waiting.Enqueue(new(record, ++_lastRecord, time, Volatile.Read(ref _confirmed), size));
        _waitingBytes += size;
    }

    /// <summary>Writes what is waiting every second, until nothing is.</summary>
    private async Task WriteRecordsAsync()
    {
        while (true)
        {
            await Task.Delay(Interval).ConfigureAwait(false);
            try
            {
                while (await Now(WriteSomeRecords).ConfigureAwait(false))
                    await LetCommitsGoFirstAsync().ConfigureAwait(false);
                Report(null);
            }
            catch (ObjectDisposedException)   // the store has written them when it closed
            {
                return;
            }
            catch (Exception e)
            {
                Report(e);
                continue;
            }
            lock (_recordsLock)
            {
                if (_waiting.Count == 0)
                {
                    _isWriting = false;
                    return;
                }
            }
        }
    }

    /// <summary>One transaction, under the store's lock.</summary>
    /// <returns>Whether more are waiting.</returns>
    private bool WriteSomeRecords()
    {
        List<Waiting> batch;
        lock (_recordsLock)
            batch = [.. _waiting.Take(Most)];
        if (batch.Count == 0)
            return false;
        using (var transaction = _db.BeginTransaction())
        {
            foreach (var record in batch)
                Write(transaction, record);
            Disk?.Invoke(false);
            transaction.Commit();
            Disk?.Invoke(true);
        }
        lock (_recordsLock)
        {
            foreach (var record in batch)
            {
                _waiting.Dequeue();
                _waitingBytes -= record.Size;
            }
            if (_gap is { } gap)   // it is added only now that the disk works, so that an outage leaves one gap
            {
                Enqueue(gap, gap.From, 0);
                _gap = null;
            }
        }
        foreach (var dropped in batch.Select(r => r.Record).OfType<GapRecord>())
            RecordsDropped?.Invoke(dropped);
        lock (_recordsLock)
            return _waiting.Count > 0;
    }

    private void Write(SqliteTransaction transaction, Waiting waiting)
    {
        var (time, last) = (Time(waiting.Time), waiting.Last);
        switch (waiting.Record)
        {
            case RequestRecord r:
                Execute(_record, transaction, waiting.Id, "request", time, last, r.Why is not null, r.Account.ToByteArray(), r.Address.ToString(),
                    Time(r.Arrived), r.Request, r.Size, r.Why, r.Name, null, null, null, null, null, r.Id.ToByteArray());
                foreach (var node in r.Nodes())
                    Execute(_recordNode, transaction, node.ToByteArray(), waiting.Id);
                break;
            case SignInRecord s:
                Execute(_record, transaction, waiting.Id, "sign_in", time, last, s.Outcome != SignInOutcome.SignedIn, s.Account?.ToByteArray(), s.Address.ToString(),
                    null, null, null, null, null, s.Login, Name(s.Outcome), s.RefusedBy is { } count ? Name(count) : null, null, null, null);
                break;
            case GapRecord g:
                Execute(_record, transaction, waiting.Id, "gap", time, last, false, null, null, null, null, null, null, null, null, null, null, Time(g.Until), g.Lost, null);
                break;
        }
    }

    /// <summary>When the store closes. What the disk does not take now is lost.</summary>
    private void WriteLastRecords()
    {
        try
        {
            while (WriteSomeRecords())
            {
            }
        }
        catch (Exception e)
        {
            Report(e);
            List<GapRecord> lost;
            lock (_recordsLock)
                lost = [.. _waiting.Select(w => w.Record as GapRecord ?? new(w.Time, w.Time, 1)), .. _gap is { } gap ? [gap] : Array.Empty<GapRecord>()];
            RecordsDropped?.Invoke(new(lost[0].From, lost[^1].Until, lost.Sum(g => g.Lost)));
        }
    }

    /// <summary>Once when writing begins to fail, and once when it succeeds again.</summary>
    private void Report(Exception? failure)
    {
        if (_hasFailed == failure is not null)
            return;
        _hasFailed = failure is not null;
        RecordsWaiting?.Invoke(failure);
    }

    /// <summary>E10: deletes the records that were made before a time, oldest first, in transactions of at most 100 rows. What they held is overwritten in the file (P7).</summary>
    /// <returns>How many rows it deleted.</returns>
    public async Task<long> DeleteRecordsAsync(DateTimeOffset before, CancellationToken cancelled = default)
    {
        var (time, deleted) = (Time(before), 0L);
        while (true)
        {
            cancelled.ThrowIfCancellationRequested();
            var rows = await Now(() => DeleteSomeRecords(time)).ConfigureAwait(false);
            deleted += rows;
            if (rows < Most)
                return deleted;
            await LetCommitsGoFirstAsync().ConfigureAwait(false);
        }
    }

    private int DeleteSomeRecords(string before)
    {
        var left = Most;
        using var transaction = _db.BeginTransaction();
        Delete(_oldestCommit, _deleteChanges, _deleteCommit);
        Delete(_oldestRecord, _deleteNodes, _deleteRecord);
        Disk?.Invoke(false);
        transaction.Commit();
        Disk?.Invoke(true);
        return Most - left;

        void Delete(SqliteCommand oldest, SqliteCommand parts, SqliteCommand whole)
        {
            while (left > 0)
            {
                Bind(oldest, transaction, [before]);
                if (oldest.ExecuteScalar() is not long number)
                    return;
                left -= Execute(parts, transaction, number, left);
                if (left > 0)
                    left -= Execute(whole, transaction, number);
            }
        }
    }

    /// <summary>Between two transactions of the store's other work, so that a commit waits for at most one of them.</summary>
    private Task LetCommitsGoFirstAsync() => Volatile.Read(ref _saving) > 0 ? Task.Delay(1) : Task.CompletedTask;

    /// <summary>As the entries of the log name it (E5).</summary>
    private static string Name<T>(T value) where T : struct, Enum => JsonSerializer.Serialize(value, StromJson.Options)[1..^1];

    /// <summary>A record that is waiting to be written.</summary>
    /// <param name="Last">The last commit that was stored when it was made.</param>
    private sealed record Waiting(object Record, long Id, DateTimeOffset Time, long Last, int Size);

    // ---- reading ----

    /// <summary>The audit log as it is now, read on a connection of its own, so that commits continue.</summary>
    public ILogReader Read()
    {
        lock (_lock)
            ObjectDisposedException.ThrowIf(_closed, this);
        return new LogReader(Connect(_path, SqliteOpenMode.ReadOnly));
    }
}
