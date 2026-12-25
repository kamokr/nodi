using static Nodi.Tests.Folder;

namespace Nodi.Tests;

/// <summary>Files as earlier versions of the store created them.</summary>
internal static class OldFile
{
    /// <summary>How the store created a file with layout 1, before the audit log had requests and sign-ins.</summary>
    private const string Layout1 = """
        CREATE TABLE Facts (Node BLOB NOT NULL, Property TEXT NOT NULL, Key TEXT NOT NULL, Json TEXT, Sealed BLOB, PRIMARY KEY (Node, Property, Key)) WITHOUT ROWID;
        CREATE TABLE Commits (Number INTEGER PRIMARY KEY, Time TEXT NOT NULL, Account BLOB, AsServer INTEGER NOT NULL, Action TEXT, ActionNode BLOB);
        CREATE INDEX CommitsInTime ON Commits (Time);
        CREATE TABLE Changes (Number INTEGER NOT NULL, Node BLOB NOT NULL, Property TEXT NOT NULL, Key TEXT NOT NULL, Before TEXT, After TEXT, PRIMARY KEY (Number, Node, Property, Key)) WITHOUT ROWID;
        CREATE INDEX ChangesOfNodes ON Changes (Node);
        CREATE TABLE Store (Name TEXT PRIMARY KEY, Value) WITHOUT ROWID;
        PRAGMA user_version = 1;
        """;

    /// <summary>How the store created a file with layout 2, before facts named files, or upgraded one of layout 1.</summary>
    private const string Layout2 = Layout1 + """

        ALTER TABLE Commits ADD COLUMN Request BLOB;
        CREATE INDEX CommitsOfRequests ON Commits (Request) WHERE Request IS NOT NULL;
        CREATE INDEX CommitsOfAccounts ON Commits (Account) WHERE Account IS NOT NULL;
        CREATE INDEX CommitsOfActions ON Commits (ActionNode) WHERE ActionNode IS NOT NULL;
        CREATE INDEX LivesOfNodes ON Changes (Node, Number, Before, After) WHERE Property = 'Nodi.Parent';
        CREATE INDEX DeletedUnder ON Changes (Before) WHERE Property = 'Nodi.Parent' AND Before IS NOT NULL;
        CREATE TABLE Records (Id INTEGER PRIMARY KEY, Kind TEXT NOT NULL, Time TEXT NOT NULL, Last INTEGER NOT NULL, Refused INTEGER NOT NULL, Account BLOB, Address TEXT,
            Arrived TEXT, Request TEXT, Size INTEGER, Why TEXT, Name TEXT, Login TEXT, Outcome TEXT, Count TEXT, Until TEXT, Lost INTEGER, Number INTEGER);
        CREATE INDEX RecordsInTime ON Records (Time);
        CREATE INDEX RefusedInTime ON Records (Time) WHERE Refused = 1;
        CREATE INDEX RecordsOfAccounts ON Records (Account) WHERE Account IS NOT NULL;
        CREATE INDEX RecordsOfCommits ON Records (Number) WHERE Number IS NOT NULL;
        CREATE TABLE RecordNodes (Node BLOB NOT NULL, Record INTEGER NOT NULL, PRIMARY KEY (Node, Record)) WITHOUT ROWID;
        CREATE INDEX NodesOfRecords ON RecordNodes (Record);
        PRAGMA user_version = 2;
        """;

    /// <summary>Creates a file with an older layout.</summary>
    /// <param name="path">The new file.</param>
    /// <param name="current">A file with the current layout, whose facts, commits and settings the new one receives.</param>
    /// <param name="layout">1 or 2.</param>
    public static void Create(string path, string current, int layout = 1)
    {
        using var db = Open(path);
        Scalar(db, layout == 1 ? Layout1 : Layout2);
        Scalar(db, $"ATTACH '{current}' AS Current");
        foreach (var (table, columns) in new[] { ("Facts", "Node, Property, Key, Json, Sealed"), ("Commits", "Number, Time, Account, AsServer, Action, ActionNode"), ("Changes", "Number, Node, Property, Key, Before, After"), ("Store", "Name, Value") })
            Scalar(db, $"INSERT INTO main.{table} ({columns}) SELECT {columns} FROM Current.{table}");
    }
}
