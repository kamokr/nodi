using Microsoft.Data.Sqlite;

namespace Strom.Tests;

/// <summary>A folder of its own for a test, deleted after it.</summary>
internal sealed class Folder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("strom-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>The file as SQLite reads it, without the store: to look at its records, or to change it as a disk or an attacker would.</summary>
    public static SqliteConnection Open(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    public static object? Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
