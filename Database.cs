using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GitSync;

/// <summary>
/// Connection and schema.
///
/// The database is a single file, Git-Sync.db, beside the executable. The
/// engine is embedded in the .exe, so there is nothing to install on the
/// target machine.
/// </summary>
internal static class Database
{
    /// <summary>
    /// The journal stays in the default mode (DELETE) on purpose. WAL is
    /// faster, but it leaves -wal and -shm files beside the database, and on an
    /// external drive pulled out without ejecting that is exactly what corrupts
    /// the set.
    /// </summary>
    private static string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = AppPaths.DatabaseFile,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true
    }.ToString();

    internal static SqliteConnection Open()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Creates the file and the tables on the first run. Idempotent.</summary>
    internal static void Prepare()
    {
        using SqliteConnection connection = Open();

        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS Filters (
                    Id         INTEGER PRIMARY KEY,
                    ParentId   INTEGER NULL REFERENCES Filters(Id) ON DELETE CASCADE,
                    Name       TEXT    NOT NULL,
                    SortOrder  INTEGER NOT NULL DEFAULT 0,
                    Expanded   INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS Sites (
                    Id       INTEGER PRIMARY KEY,
                    Host     TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    ApiType  TEXT NOT NULL,
                    Token    TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS Repos (
                    Id            INTEGER PRIMARY KEY,
                    Name          TEXT    NOT NULL,
                    SiteId        INTEGER NOT NULL REFERENCES Sites(Id),
                    Path          TEXT    NOT NULL,
                    Folder        TEXT    NOT NULL,
                    FilterId      INTEGER NULL REFERENCES Filters(Id),
                    LatestTag     TEXT    NULL,
                    LatestDate    TEXT    NULL,
                    LatestKind    INTEGER NOT NULL DEFAULT 0,
                    CurrentTag    TEXT    NULL,
                    CurrentDate   TEXT    NULL,
                    CurrentKind   INTEGER NOT NULL DEFAULT 0,
                    SelectedTag   TEXT    NULL,
                    SelectedDate  TEXT    NULL,
                    SelectedKind  INTEGER NOT NULL DEFAULT 0,
                    CurrentFiles  TEXT    NOT NULL DEFAULT '',
                    Error         TEXT    NOT NULL DEFAULT '',
                    CheckedAt     TEXT    NULL,
                    KeepPrevious  INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS PreviousVersions (
                    Id      INTEGER PRIMARY KEY,
                    RepoId  INTEGER NOT NULL REFERENCES Repos(Id) ON DELETE CASCADE,
                    Tag     TEXT    NOT NULL,
                    Date    TEXT    NULL,
                    Kind    INTEGER NOT NULL DEFAULT 0,
                    Files   TEXT    NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS Preferences (
                    Key    TEXT PRIMARY KEY,
                    Value  TEXT NOT NULL
                );
                """;

            command.ExecuteNonQuery();
        }

        // Added after the first version: databases created before it lack the
        // column, and CREATE TABLE IF NOT EXISTS above does not add it to them.
        EnsureColumn(connection, "Repos", "KeepPrevious", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "Repos", "KeepVersions", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "Repos", "IgnoreOnRefresh", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "Repos", "IgnorePrereleases", "INTEGER NOT NULL DEFAULT 0");

        // The full source code cloned with Git (SourceSync): asked for by this
        // repo alone, and the clone's state after its last sync.
        EnsureColumn(connection, "Repos", "FullSource", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "Repos", "SourceCommit", "TEXT NULL");
        EnsureColumn(connection, "Repos", "SourceDate", "TEXT NULL");
        EnsureColumn(connection, "Repos", "SourceBranch", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "Repos", "SourceError", "TEXT NOT NULL DEFAULT ''");

        // The commit the site's branch was at when Refresh last asked: ahead
        // of the clone's, the source code has an update to download.
        EnsureColumn(connection, "Repos", "SourceLatest", "TEXT NULL");

        // Out of the Files tab's "full source code for every repository".
        EnsureColumn(connection, "Repos", "IgnoreSource", "INTEGER NOT NULL DEFAULT 0");

        // Files the clone could not have, their names not allowed on Windows.
        EnsureColumn(connection, "Repos", "SourceLeftOut", "TEXT NOT NULL DEFAULT ''");

        // Submodules at their newest commit: the one the project links to is gone from their site.
        EnsureColumn(connection, "Repos", "SourceUnpinned", "TEXT NOT NULL DEFAULT ''");

        // "Download releases" and "Show source code with releases" for this
        // repository alone; the Files tab's own settings cover every one.
        EnsureColumn(connection, "Repos", "DownloadReleases", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "Repos", "ShowSource", "INTEGER NOT NULL DEFAULT 0");

        // Current's files all deleted from the disk, as Refresh last found.
        EnsureColumn(connection, "Repos", "CurrentGone", "INTEGER NOT NULL DEFAULT 0");

        // "Favorite" (Edit): a star beside the name, and "Favorites on top".
        EnsureColumn(connection, "Repos", "Favorite", "INTEGER NOT NULL DEFAULT 0");

        // The newest release when the Selected version was chosen: only a
        // newer one is offered. Versions selected before this existed start
        // from the Latest known now, or every one of them would be offered an
        // update already turned down. The tag last: it says the three are there.
        EnsureColumn(connection, "Repos", "StayedDate", "TEXT NULL");
        EnsureColumn(connection, "Repos", "StayedKind", "INTEGER NOT NULL DEFAULT 0");

        if (EnsureColumn(connection, "Repos", "StayedTag", "TEXT NULL"))
        {
            using SqliteCommand start = connection.CreateCommand();
            start.CommandText = """
                UPDATE Repos SET StayedTag = LatestTag, StayedDate = LatestDate, StayedKind = LatestKind
                 WHERE SelectedTag IS NOT NULL
                """;
            start.ExecuteNonQuery();
        }

        EnsureSites(connection);
    }

    /// <summary>
    /// The three supported sites, one per API. Each API needs its own code,
    /// so the user cannot add or delete sites — only set their tokens — and
    /// they are put back on every start if a row is ever missing. OR IGNORE
    /// keeps the existing rows, and with them the saved tokens.
    /// </summary>
    private static void EnsureSites(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO Sites (Host, ApiType) VALUES
                ('github.com',   'GitHub'),
                ('gitlab.com',   'GitLab'),
                ('codeberg.org', 'Gitea');
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Adds a column if the table does not have it yet. CREATE TABLE IF NOT
    /// EXISTS does not reach a table that already exists, so every column added
    /// in a later version has to be added here, or the database of whoever used
    /// the previous version breaks on the first query.
    /// </summary>
    /// <returns>True when it was missing, and has just been added.</returns>
    internal static bool EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        using (SqliteCommand query = connection.CreateCommand())
        {
            query.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $column";
            query.Parameters.AddWithValue("$column", column);

            if (Convert.ToInt32(query.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0)
            {
                return false;
            }
        }

        using SqliteCommand alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
        return true;
    }

    // ---------- value conversion shared by the stores ----------

    /// <summary>Dates go to the database as round-trip UTC text, never in the machine's culture.</summary>
    internal static object DateValue(DateTimeOffset? date) =>
        date is { } d ? d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : DBNull.Value;

    internal static DateTimeOffset? ReadDate(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            reader.GetString(ordinal), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date)
            ? date
            : null;
    }

    internal static object NullableId(long? id) => id is { } value ? value : DBNull.Value;
}

/// <summary>
/// One command of a store, on the caller's transaction when there is one,
/// otherwise on a connection of its own.
///
/// An import writes a row per repository. As separate transactions each one
/// waits for the disk — the DELETE journal syncs on every commit — and 1,500
/// repositories took four minutes; in one transaction they take a moment, and
/// a failure halfway leaves nothing half-imported.
/// </summary>
internal sealed class StoreCommand : IDisposable
{
    private readonly SqliteConnection? _ownConnection;

    internal SqliteCommand Command { get; }

    internal StoreCommand(SqliteTransaction? transaction)
    {
        if (transaction is null)
        {
            _ownConnection = Database.Open();
            Command = _ownConnection.CreateCommand();
        }
        else
        {
            // Microsoft.Data.Sqlite refuses a command without its transaction
            // on a connection that has one open.
            Command = transaction.Connection!.CreateCommand();
            Command.Transaction = transaction;
        }
    }

    public void Dispose()
    {
        Command.Dispose();
        _ownConnection?.Dispose();
    }
}
