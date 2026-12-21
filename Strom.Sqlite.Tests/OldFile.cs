using static Strom.Tests.Folder;

namespace Strom.Tests;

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

    /// <summary>Creates a file with layout 1.</summary>
    /// <param name="path">The new file.</param>
    /// <param name="current">A file with the current layout, whose facts, commits and settings the new one receives.</param>
    public static void Create(string path, string current)
    {
        using var db = Open(path);
        Scalar(db, Layout1);
        Scalar(db, $"ATTACH '{current}' AS Current");
        foreach (var (table, columns) in new[] { ("Facts", "*"), ("Commits", "Number, Time, Account, AsServer, Action, ActionNode"), ("Changes", "*"), ("Store", "*") })
            Scalar(db, $"INSERT INTO main.{table} SELECT {columns} FROM Current.{table}");
    }
}
