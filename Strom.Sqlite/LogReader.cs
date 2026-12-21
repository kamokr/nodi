using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Strom;

public sealed partial class SqliteStore
{
    /// <summary>Reads the audit log as it was when the reader was created, in one transaction.</summary>
    private sealed class LogReader : ILogReader
    {
        /// <summary>Records that match a node or an account are looked up in the indexes, unless they are more than this: then most records are, and reading them in their order finds them soon.</summary>
        private const int MostListed = 10_000;

        private const string OfRecord = "r.Id, r.Kind, r.Time, r.Last, r.Account, r.Address, r.Arrived, r.Request, r.Size, r.Why, r.Name, r.Login, r.Outcome, r.Count, r.Until, r.Lost";
        private const int OfCommit = 6;   // the columns before those of its request

        private readonly SqliteConnection _db;
        private readonly SqliteCommand _changes, _changesOfNode, _lives;

        public LogReader(SqliteConnection db)
        {
            _db = db;
            _changes = Command(db, null, "SELECT Node, Property, Key, Before, After FROM Changes WHERE Number = $number ORDER BY Node, Property, Key");
            _changesOfNode = Command(db, null, "SELECT Node, Property, Key, Before, After FROM Changes WHERE Number = $number AND Node = $node ORDER BY Property, Key");
            _lives = Command(db, null, "SELECT Number, Before, After FROM Changes WHERE Node = $node AND Property = 'Strom.Parent' ORDER BY Number");
            Run(db, null, "PRAGMA temp_store = MEMORY; BEGIN; SELECT Value FROM Store WHERE Name = 'Last'");   // the transaction begins with the first read
        }

        public IEnumerable<LogRecord> Records(LogQuery query)
        {
            var (from, to) = (query.From is { } first ? Time(first) : "", query.To is { } last ? Time(last) : "~");
            var after = query.After;
            var time = after is null ? to : Time(after.Time);
            var (commitsListed, othersListed) = List(query);

            // at the same time, commits come first; a commit that is continued is read again
            var number = after is null or { IsCommit: false } ? long.MinValue : after.Changes > 0 ? after.Id + 1 : after.Id;
            var id = after is null ? long.MinValue : after.IsCommit ? long.MaxValue : after.Id;
            using var commits = query.RefusedOnly ? null : Command(_db, null, $"""
                SELECT c.Number, c.Time, c.Account, c.AsServer, c.Action, c.ActionNode, {OfRecord}
                FROM {(commitsListed ? "temp.ListedCommits l CROSS JOIN Commits c ON c.Number = l.Id" : "Commits c")} LEFT JOIN Records r ON r.Number = c.Number
                WHERE (c.Time, c.Number) < ($time, $number) AND c.Time >= $from ORDER BY c.Time DESC, c.Number DESC
                """, time, number, from);
            using var others = Command(_db, null, $"""
                SELECT {OfRecord}
                FROM {(othersListed ? "temp.ListedRecords l CROSS JOIN Records r ON r.Id = l.Id" : "Records r")}
                WHERE (r.Time, r.Id) < ($time, $id) AND r.Time >= $from AND r.Number IS NULL {(query.RefusedOnly ? "AND r.Refused = 1" : "")} ORDER BY r.Time DESC, r.Id DESC
                """, time, id, from);
            using var commit = commits?.ExecuteReader();
            using var other = others.ExecuteReader();
            var (nextCommit, nextOther) = (NextCommit(), NextOther());
            while ((nextCommit ?? nextOther) is not null)
            {
                if (nextOther is null || nextCommit?.Position.Time >= nextOther.Position.Time)
                {
                    yield return nextCommit!;
                    nextCommit = NextCommit();
                }
                else
                {
                    yield return nextOther;
                    nextOther = NextOther();
                }
            }

            LogRecord? NextCommit()
            {
                if (commit is null || !commit.Read())
                    return null;
                var (n, made) = (commit.GetInt64(0), Moment(commit, 1));
                var of = new LoggedCommit(n, made, IdAt(commit, 2), commit.GetBoolean(3), IdAt(commit, 5) is { } node ? new ActionCall(commit.GetString(4), node) : null);
                return new(new(made, true, n), n, of, commit.IsDBNull(OfCommit) ? null : RequestAt(commit, OfCommit));
            }

            LogRecord? NextOther() => other.Read() ? RecordAt(other) : null;
        }

        public IEnumerable<LoggedChange> Changes(long commit, Uuid? node = null)
        {
            var command = node is null ? _changes : _changesOfNode;
            Bind(command, null, node is { } id ? [commit, id.ToByteArray()] : [commit]);
            using var row = command.ExecuteReader();
            while (row.Read())
                yield return new(IdAt(row, 0)!.Value, row.GetString(1), row.GetString(2) is { Length: > 0 } key ? key : null, TextAt(row, 3), TextAt(row, 4));
        }

        public IReadOnlyList<(long Commit, string? Before, string? After)> Lives(Uuid node)
        {
            List<(long, string?, string?)> lives = [];
            Bind(_lives, null, [node.ToByteArray()]);
            using var row = _lives.ExecuteReader();
            while (row.Read())
                lives.Add((row.GetInt64(0), TextAt(row, 1), TextAt(row, 2)));
            return lives;
        }

        public IReadOnlyList<Uuid> DeletedUnder(Uuid parent)
        {
            List<Uuid> deleted = [];
            using var read = Command(_db, null, "SELECT Node FROM Changes WHERE Property = 'Strom.Parent' AND Before = $parent", $"\"{parent}\"");
            using var row = read.ExecuteReader();
            while (row.Read())
                deleted.Add(IdAt(row, 0)!.Value);
            return deleted;
        }

        public void Dispose() => _db.Dispose();

        // ---- looking up ----

        /// <summary>Lists what a search for nodes or for an account needs, by the indexes, unless it is too much.</summary>
        private (bool Commits, bool Others) List(LogQuery query)
        {
            if (query.Nodes is null && query.Account is null)
                return (false, false);
            Run(_db, null, """
                CREATE TEMP TABLE IF NOT EXISTS Wanted (Node BLOB PRIMARY KEY) WITHOUT ROWID;
                CREATE TEMP TABLE IF NOT EXISTS ListedCommits (Id INTEGER PRIMARY KEY);
                CREATE TEMP TABLE IF NOT EXISTS ListedRecords (Id INTEGER PRIMARY KEY);
                """);
            foreach (var node in query.Nodes ?? [query.Account!.Value])
                Run(_db, null, "INSERT INTO Wanted VALUES ($node)", node.ToByteArray());
            const string Wanted = "IN (SELECT Node FROM Wanted)";
            string[] commits = [$"Number FROM Commits WHERE Account {Wanted}"], others = [$"Id FROM Records WHERE Account {Wanted}"];
            if (query.Nodes is not null)
            {
                commits = [.. commits, $"Number FROM Changes WHERE Node {Wanted}", $"Number FROM Commits WHERE ActionNode {Wanted}",
                    $"Number FROM Records WHERE Number IS NOT NULL AND Id IN (SELECT Record FROM RecordNodes WHERE Node {Wanted})"];
                others = [.. others, $"Record FROM RecordNodes WHERE Node {Wanted}"];
            }
            return (Fill("ListedCommits", commits), Fill("ListedRecords", others));

            bool Fill(string table, string[] found)
            {
                foreach (var some in found)
                    Run(_db, null, $"INSERT OR IGNORE INTO {table} SELECT DISTINCT {some} LIMIT {MostListed + 1}");
                return (long)Scalar(_db, $"SELECT count(*) FROM {table}")! <= MostListed;
            }
        }

        // ---- rows ----

        private static LogRecord RecordAt(SqliteDataReader row)
        {
            var (id, kind, time, last) = (row.GetInt64(0), row.GetString(1), Moment(row, 2), row.GetInt64(3));
            var position = new LogPosition(time, false, id);
            return kind switch
            {
                "request" => new(position, last, Request: RequestAt(row, 0)),
                "sign_in" => new(position, last, SignIn: new(time, IPAddress.Parse(row.GetString(5)), IdAt(row, 4), TextAt(row, 11), Named<SignInOutcome>(row.GetString(12)), TextAt(row, 13) is { } count ? Named<SignInCount>(count) : null)),
                _ => new(position, last, Gap: new(time, Moment(row, 14), row.GetInt64(15))),
            };
        }

        /// <summary>Without its id, which only stands in the record of its commit.</summary>
        private static RequestRecord RequestAt(SqliteDataReader row, int i)
            => new(default, Moment(row, i + 6), Moment(row, i + 2), IdAt(row, i + 4)!.Value, IPAddress.Parse(row.GetString(i + 5)), TextAt(row, i + 7), row.GetInt32(i + 8), TextAt(row, i + 9), TextAt(row, i + 10));

        private static T Named<T>(string name) => JsonSerializer.Deserialize<T>($"\"{name}\"", StromJson.Options)!;
        private static DateTimeOffset Moment(SqliteDataReader row, int i) => DateTimeOffset.Parse(row.GetString(i), CultureInfo.InvariantCulture);
        private static Uuid? IdAt(SqliteDataReader row, int i) => row.IsDBNull(i) ? null : new Uuid(row.GetFieldValue<byte[]>(i));
        private static string? TextAt(SqliteDataReader row, int i) => row.IsDBNull(i) ? null : row.GetString(i);
    }
}
