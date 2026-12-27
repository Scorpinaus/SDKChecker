using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Storage;

public sealed class SqliteScanStore : IDesktopScanStore, IScanSettingsStore, IUpdateHistory
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter<SdkMatchStatus>() }
    };

    public Task<ScanSnapshot?> LoadLatestDesktopAsync(CancellationToken token)
        => Task.Run(() => Load(null, token), token);

    public Task<ScanSettings?> LoadSettingsAsync(CancellationToken token) => Task.Run(() =>
    {
        using var db = Open(token);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT settings_v1 FROM scan_settings WHERE id = 1";
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<ScanSettings>(json, Json) : null;
    }, token);

    public Task SaveSettingsAsync(ScanSettings settings, CancellationToken token) => Task.Run(() =>
    {
        using var db = Open(token);
        using var command = db.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO scan_settings(id, settings_v1) VALUES (1, $settings)";
        command.Parameters.AddWithValue("$settings", JsonSerializer.Serialize(settings, Json));
        token.ThrowIfCancellationRequested();
        command.ExecuteNonQuery();
    }, token);

    private readonly string? path;

    public Task RecordAsync(UpdateAttempt attempt) => Task.Run(() =>
    {
        using var db = Open(CancellationToken.None);
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO simulated_updates(id, attempt_v1) VALUES ($id, $attempt)
            ON CONFLICT(id) DO UPDATE SET attempt_v1 = excluded.attempt_v1
            """;
        command.Parameters.AddWithValue("$id", attempt.Id.ToString());
        command.Parameters.AddWithValue("$attempt", JsonSerializer.Serialize(attempt));
        command.ExecuteNonQuery();
    });

    public Task<IReadOnlyList<UpdateAttempt>> RecentAsync(CancellationToken token) =>
        Task.Run<IReadOnlyList<UpdateAttempt>>(() =>
        {
            using var db = Open(token);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT attempt_v1 FROM simulated_updates ORDER BY rowid DESC LIMIT 20";
            using var reader = command.ExecuteReader();
            var attempts = new List<UpdateAttempt>();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                attempts.Add(JsonSerializer.Deserialize<UpdateAttempt>(reader.GetString(0)) ?? throw new InvalidDataException());
            }
            return attempts;
        }, token);

    public SqliteScanStore() { }

    public SqliteScanStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        path = Path.GetFullPath(databasePath);
    }

    private static string LocalPath()
    {
#if DEBUG
        // Allow manual first-launch checks without touching the personal inventory.
        if (Environment.GetEnvironmentVariable("SDKCHECKER_TEST_DB") is { Length: > 0 } testPath)
            return Path.GetFullPath(testPath);
#endif
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root))
            throw new DirectoryNotFoundException("Local application data folder unavailable.");
        return Path.Combine(root, "SDKChecker", "inventory.db");
    }

    // SQLite calls are synchronous. Keep them off the calling thread.
    public Task<ScanSnapshot?> LoadAsync(string scope, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        return Task.Run(() => Load(scope, cancellationToken), cancellationToken);
    }

    public Task<bool> SaveAsync(ScanSnapshot snapshot, ScanStatus status, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            if (status != ScanStatus.Successful) return false;
            ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Scope);
            if (snapshot.CompletedAt < snapshot.StartedAt)
                throw new ArgumentException("Scan ended before it started.", nameof(snapshot));

            Save(snapshot, cancellationToken);
            return true;
        }, cancellationToken);

    private SqliteConnection Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var database = path ?? LocalPath();
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Pooling = false, ForeignKeys = true, DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            using var schema = connection.CreateCommand();
            schema.CommandText = """
                CREATE TABLE IF NOT EXISTS simulated_updates (
                    id TEXT PRIMARY KEY, attempt_v1 TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS scan_settings (
                    id INTEGER PRIMARY KEY CHECK(id = 1), settings_v1 TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS scans (
                    scope TEXT PRIMARY KEY NOT NULL, started TEXT NOT NULL, completed TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS observations (
                    ordinal INTEGER PRIMARY KEY,
                    scope TEXT NOT NULL REFERENCES scans(scope) ON DELETE CASCADE,
                    environment TEXT NOT NULL, technology TEXT NOT NULL, canonical TEXT NOT NULL,
                    version TEXT, observed TEXT NOT NULL, source TEXT NOT NULL,
                    architecture TEXT, component TEXT
                );
                CREATE TABLE IF NOT EXISTS project_links (
                    ordinal INTEGER PRIMARY KEY,
                    scope TEXT NOT NULL REFERENCES scans(scope) ON DELETE CASCADE,
                    environment TEXT NOT NULL, technology TEXT NOT NULL, canonical TEXT NOT NULL,
                    project TEXT NOT NULL, evidence TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS cpp_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS composer_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS php_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS flutter_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS dart_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS rust_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    metadata TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS java_observations (
                    ordinal INTEGER PRIMARY KEY REFERENCES observations(ordinal) ON DELETE CASCADE,
                    jdk INTEGER NOT NULL, vendor TEXT, jvm TEXT
                );
                CREATE TABLE IF NOT EXISTS desktop_results (
                    ordinal INTEGER PRIMARY KEY,
                    scope TEXT UNIQUE NOT NULL REFERENCES scans(scope) ON DELETE CASCADE,
                    details_v1 TEXT NOT NULL
                );
                """;
            schema.ExecuteNonQuery();
            token.ThrowIfCancellationRequested();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteCommand Command(SqliteTransaction transaction, string scope, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$scope", scope);
        return command;
    }

    private static void Insert(SqliteCommand command, InstallationId id, params (string Name, string? Value)[] fields)
    {
        if (command.Parameters.Count == 1) // Only the scope has been bound.
        {
            command.Parameters.Add("$environment", SqliteType.Text);
            command.Parameters.Add("$technology", SqliteType.Text);
            command.Parameters.Add("$canonical", SqliteType.Text);
            foreach (var (name, _) in fields)
                command.Parameters.Add(name, SqliteType.Text);
        }
        command.Parameters["$environment"].Value = id.EnvironmentId;
        command.Parameters["$technology"].Value = id.TechnologyId;
        command.Parameters["$canonical"].Value = id.CanonicalLocation;
        foreach (var (name, value) in fields)
            command.Parameters[name].Value = (object?)value ?? DBNull.Value;
        command.ExecuteNonQuery();
    }

    private void Save(ScanSnapshot snapshot, CancellationToken token)
    {
        using var db = Open(token);
        using var transaction = db.BeginTransaction();
        using var replace = Command(transaction, snapshot.Scope, """
            DELETE FROM scans WHERE scope = $scope;
            INSERT INTO scans(scope, started, completed) VALUES ($scope, $started, $completed);
            """);
        replace.Parameters.AddWithValue("$started", snapshot.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        replace.Parameters.AddWithValue("$completed", snapshot.CompletedAt.ToString("O", CultureInfo.InvariantCulture));
        replace.ExecuteNonQuery();

        using var observation = Command(transaction, snapshot.Scope, """
            INSERT INTO observations(scope, environment, technology, canonical, version, observed, source, architecture, component)
            VALUES ($scope, $environment, $technology, $canonical, $version, $observed, $source, $architecture, $component)
            """);
        var installations = new HashSet<InstallationId>();
        using var java = db.CreateCommand();
        java.Transaction = transaction;
        java.CommandText = "INSERT INTO java_observations(ordinal, jdk, vendor, jvm) VALUES (last_insert_rowid(), $jdk, $vendor, $jvm)";
        java.Parameters.Add("$jdk", SqliteType.Integer);
        java.Parameters.Add("$vendor", SqliteType.Text);
        java.Parameters.Add("$jvm", SqliteType.Text);
        foreach (var row in snapshot.Observations)
        {
            token.ThrowIfCancellationRequested();
            installations.Add(row.Id);
            Insert(observation, row.Id, ("$version", row.Version), ("$observed", row.ObservedLocation),
                ("$source", row.Source), ("$architecture", row.Architecture), ("$component", row.ComponentName));
            if (row.Cpp is { } cpp)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO cpp_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(cpp));
                insert.ExecuteNonQuery();
            }
            if (row.Composer is { } composer)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO composer_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(composer));
                insert.ExecuteNonQuery();
            }
            if (row.Php is { } php)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO php_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(php));
                insert.ExecuteNonQuery();
            }
            if (row.Flutter is { } flutter)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO flutter_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(flutter));
                insert.ExecuteNonQuery();
            }
            if (row.Dart is { } dart)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO dart_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(dart));
                insert.ExecuteNonQuery();
            }
            if (row.Rust is { } rust)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO rust_observations VALUES (last_insert_rowid(), $data)";
                insert.Parameters.AddWithValue("$data", JsonSerializer.Serialize(rust));
                insert.ExecuteNonQuery();
            }
            if (row.Java is { } metadata)
            {
                java.Parameters["$jdk"].Value = metadata.IsJdk;
                java.Parameters["$vendor"].Value = (object?)metadata.Vendor ?? DBNull.Value;
                java.Parameters["$jvm"].Value = (object?)metadata.Jvm ?? DBNull.Value;
                java.ExecuteNonQuery();
            }
        }

        using var link = Command(transaction, snapshot.Scope, """
            INSERT INTO project_links(scope, environment, technology, canonical, project, evidence)
            VALUES ($scope, $environment, $technology, $canonical, $project, $evidence)
            """);
        foreach (var row in snapshot.ProjectLinks)
        {
            token.ThrowIfCancellationRequested();
            if (!installations.Contains(row.InstallationId))
                throw new InvalidDataException("Project link targets an installation outside this snapshot.");
            Insert(link, row.InstallationId, ("$project", row.ProjectPath), ("$evidence", row.Evidence));
        }

        if (snapshot.Desktop is { } details)
        {
            token.ThrowIfCancellationRequested();
            using var insert = Command(transaction, snapshot.Scope,
                "INSERT INTO desktop_results(scope, details_v1) VALUES ($scope, $details)");
            insert.Parameters.AddWithValue("$details", JsonSerializer.Serialize(details, Json));
            insert.ExecuteNonQuery();
        }

        // Disposing an uncommitted transaction restores the previous scope, including its children.
        token.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    private static InstallationId Identity(SqliteDataReader reader)
        => new(reader.GetString(0), reader.GetString(1), reader.GetString(2));

    private static string? Optional(SqliteDataReader reader, int index)
        => reader.IsDBNull(index) ? null : reader.GetString(index);

    private ScanSnapshot? Load(string? scope, CancellationToken token)
    {
        using var db = Open(token);
        using var transaction = db.BeginTransaction(deferred: true);
        if (scope == null)
        {
            using var latest = db.CreateCommand();
            latest.Transaction = transaction;
            latest.CommandText = "SELECT scope FROM desktop_results ORDER BY ordinal DESC LIMIT 1";
            if (latest.ExecuteScalar() is not string last) return null;
            scope = last;
        }
        using var scan = Command(transaction, scope, "SELECT started, completed FROM scans WHERE scope = $scope");
        DateTimeOffset started, completed;
        using (var reader = scan.ExecuteReader())
        {
            token.ThrowIfCancellationRequested();
            if (!reader.Read()) return null;
            started = DateTimeOffset.ParseExact(reader.GetString(0), "O", CultureInfo.InvariantCulture);
            completed = DateTimeOffset.ParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture);
        }

        var observations = new List<InstallationObservation>();
        using var rows = Command(transaction, scope, """
            SELECT environment, technology, canonical, version, observed, source, architecture, component,
                java.jdk, java.vendor, java.jvm, rust.metadata, dart.metadata, flutter.metadata, php.metadata, composer.metadata, cpp.metadata
            FROM observations LEFT JOIN java_observations AS java ON java.ordinal = observations.ordinal
            LEFT JOIN cpp_observations AS cpp ON cpp.ordinal = observations.ordinal
            LEFT JOIN composer_observations AS composer ON composer.ordinal = observations.ordinal
            LEFT JOIN php_observations AS php ON php.ordinal = observations.ordinal
            LEFT JOIN flutter_observations AS flutter ON flutter.ordinal = observations.ordinal
            LEFT JOIN dart_observations AS dart ON dart.ordinal = observations.ordinal
            LEFT JOIN rust_observations AS rust ON rust.ordinal = observations.ordinal
            WHERE scope = $scope ORDER BY observations.ordinal
            """);
        using (var reader = rows.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                observations.Add(new(Identity(reader), Optional(reader, 3), reader.GetString(4), reader.GetString(5))
                {
                    Architecture = Optional(reader, 6),
                    ComponentName = Optional(reader, 7),
                    Cpp = reader.IsDBNull(16) ? null : JsonSerializer.Deserialize<CppInstallation>(reader.GetString(16)),
                    Composer = reader.IsDBNull(15) ? null : JsonSerializer.Deserialize<ComposerInstallation>(reader.GetString(15)),
                    Php = reader.IsDBNull(14) ? null : JsonSerializer.Deserialize<PhpInstallation>(reader.GetString(14)),
                    Flutter = reader.IsDBNull(13) ? null : JsonSerializer.Deserialize<FlutterInstallation>(reader.GetString(13)),
                    Dart = reader.IsDBNull(12) ? null : JsonSerializer.Deserialize<DartInstallation>(reader.GetString(12)),
                    Rust = reader.IsDBNull(11) ? null : JsonSerializer.Deserialize<RustInstallation>(reader.GetString(11)),
                    Java = reader.IsDBNull(8) ? null : new(reader.GetBoolean(8), Optional(reader, 9), Optional(reader, 10))
                });
            }
        }

        var links = new List<ProjectLink>();
        using var projects = Command(transaction, scope, """
            SELECT environment, technology, canonical, project, evidence
            FROM project_links WHERE scope = $scope ORDER BY ordinal
            """);
        using (var reader = projects.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                links.Add(new(reader.GetString(3), Identity(reader), reader.GetString(4)));
            }
        }
        token.ThrowIfCancellationRequested();
        using var details = Command(transaction, scope, "SELECT details_v1 FROM desktop_results WHERE scope = $scope");
        var desktop = details.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<DesktopResults>(json, Json) ?? throw new InvalidDataException("Invalid saved results.")
            : null;
        return new(scope, started, completed, observations, links) { Desktop = desktop };
    }
}
