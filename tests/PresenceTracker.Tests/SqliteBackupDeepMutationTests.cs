using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PresenceTracker.Application;
using PresenceTracker.Infrastructure;
using PresenceTracker.Persistence;

namespace PresenceTracker.Tests;

public sealed class SqliteBackupDeepMutationTests
{
    [Fact]
    public async Task CreateBackupLogsInformationAndRestoreLogsOnSuccess()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync();
        var logger = new RecordingLogger<SqliteBackupService>();
        var service = new SqliteBackupService(logger, fixture.Paths);
        var backup = await service.CreateBackupAsync();
        Assert.NotNull(backup);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Backup SQLite criado"));

        logger.Entries.Clear();
        await fixture.WriteTargetPercentAsync(12m);
        _ = await service.RestoreBackupAsync(backup!);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("restaurado"));
        Assert.Equal(40m, await fixture.ReadTargetPercentAsync());
    }

    [Fact]
    public async Task CreateBackupLogsAndRethrowsWhenCopyFails()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync();
        var logger = new RecordingLogger<SqliteBackupService>();
        Directory.CreateDirectory(fixture.Paths.DefaultBackupDirectory);
        using var blocker = new FileStream(fixture.Paths.Database, FileMode.Open, FileAccess.Read, FileShare.None);
        var service = new SqliteBackupService(logger, fixture.Paths);

        await Assert.ThrowsAnyAsync<Exception>(() => service.CreateBackupAsync());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Falha ao criar backup"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(720)]
    public async Task CreateBackupIfDueHonorsInclusiveIntervalBounds(int hours)
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync(intervalHours: hours);
        var stale = Path.Combine(fixture.Paths.DefaultBackupDirectory, "presence-boundary.ptbackup");
        await File.WriteAllBytesAsync(stale, [1]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-(hours + 1)));
        var path = await fixture.CreateService().CreateBackupIfDueAsync();
        Assert.NotNull(path);
    }

    [Fact]
    public async Task CreateBackupIfDueCreatesFirstBackupWhenDirectoryIsEmpty()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync(intervalHours: 6);
        foreach (var file in Directory.GetFiles(fixture.Paths.DefaultBackupDirectory, "presence-*"))
            File.Delete(file);

        var path = await fixture.CreateService().CreateBackupIfDueAsync();
        Assert.NotNull(path);
        Assert.True(File.Exists(path!));
    }

    [Fact]
    public async Task CreateBackupIfDueRunsWhenMostRecentBackupIsExactlyIntervalAgo()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync(intervalHours: 4);
        var older = Path.Combine(fixture.Paths.DefaultBackupDirectory, "presence-older.ptbackup");
        var newer = Path.Combine(fixture.Paths.DefaultBackupDirectory, "presence-newer.ptbackup");
        await File.WriteAllBytesAsync(older, [1]);
        await File.WriteAllBytesAsync(newer, [2]);
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-10));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddHours(-4));
        var path = await fixture.CreateService().CreateBackupIfDueAsync();
        Assert.NotNull(path);
    }

    [Fact]
    public async Task CreateBackupIfDueSkipsWhenLatestBackupIsStillWithinInterval()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync(intervalHours: 6);
        var fresh = Path.Combine(fixture.Paths.DefaultBackupDirectory, "presence-fresh.ptbackup");
        await File.WriteAllBytesAsync(fresh, [1]);
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddHours(-2));
        Assert.Null(await fixture.CreateService().CreateBackupIfDueAsync());
    }

    [Fact]
    public async Task ReadBackupSettingsUsesDefaultDirectoryWhenBackupFolderBlank()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync();
        SqliteConnection.ClearAllPools();
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.Paths.Database, Mode = SqliteOpenMode.ReadWrite
        }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Settings SET BackupFolder = '' WHERE Id = 1;";
            await command.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var path = await fixture.CreateService().CreateBackupAsync();
        Assert.NotNull(path);
        Assert.StartsWith(fixture.Paths.DefaultBackupDirectory, path!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestoreLogsErrorAndRethrowsWhenValidationFails()
    {
        await using var fixture = await DeepBackupFixture.CreateInitializedAsync();
        var logger = new RecordingLogger<SqliteBackupService>();
        var service = new SqliteBackupService(logger, fixture.Paths);
        var bad = Path.Combine(fixture.Root, "broken.ptbackup");
        await File.WriteAllTextAsync(bad, "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.RestoreBackupAsync(bad));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Falha ao restaurar"));
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullDisposable.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class TestBackupPaths(string root) : IBackupPaths
    {
        public string Database => Path.Combine(root, "presence.db");
        public string DefaultBackupDirectory => Path.Combine(root, "backups");
        public void EnsureDirectories()
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(DefaultBackupDirectory);
        }
    }

    private sealed class DeepBackupFixture : IAsyncDisposable
    {
        private DeepBackupFixture(TestBackupPaths paths) { Paths = paths; Root = Path.GetDirectoryName(paths.Database)!; }

        public TestBackupPaths Paths { get; }
        public string Root { get; }

        public static async Task<DeepBackupFixture> CreateInitializedAsync(int intervalHours = 24)
        {
            var root = Path.Combine(Path.GetTempPath(), "pt-backup-deep", Guid.NewGuid().ToString("N"));
            var paths = new TestBackupPaths(root);
            paths.EnsureDirectories();
            var options = new DbContextOptionsBuilder<TrackerDbContext>().UseSqlite($"Data Source={paths.Database}").Options;
            await using (var db = new TrackerDbContext(options))
            {
                var repository = new EfTrackerRepository(db, new LocalHolidayProvider());
                await repository.InitializeAsync();
                var settings = await db.Settings.SingleAsync();
                settings.BackupIntervalHours = intervalHours;
                settings.BackupFolder = paths.DefaultBackupDirectory;
                settings.BackupRetentionCount = 5;
                await db.SaveChangesAsync();
            }
            SqliteConnection.ClearAllPools();
            return new DeepBackupFixture(paths);
        }

        public SqliteBackupService CreateService() =>
            new(NullLogger<SqliteBackupService>.Instance, Paths);

        public async Task<decimal> ReadTargetPercentAsync()
        {
            SqliteConnection.ClearAllPools();
            var options = new DbContextOptionsBuilder<TrackerDbContext>().UseSqlite($"Data Source={Paths.Database}").Options;
            await using var db = new TrackerDbContext(options);
            return (await db.Settings.AsNoTracking().SingleAsync()).TargetPercent;
        }

        public async Task WriteTargetPercentAsync(decimal value)
        {
            SqliteConnection.ClearAllPools();
            var options = new DbContextOptionsBuilder<TrackerDbContext>().UseSqlite($"Data Source={Paths.Database}").Options;
            await using var db = new TrackerDbContext(options);
            var settings = await db.Settings.SingleAsync();
            settings.TargetPercent = value;
            await db.SaveChangesAsync();
            SqliteConnection.ClearAllPools();
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(Root, true); } catch { /* ignore */ }
            return ValueTask.CompletedTask;
        }
    }
}