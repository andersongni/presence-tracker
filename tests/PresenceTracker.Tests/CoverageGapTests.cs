using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PresenceTracker.Application;
using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;
using PresenceTracker.Persistence;

namespace PresenceTracker.Tests;

[Collection("AppDataPaths")]
public sealed class CoverageGapTests
{
    [Fact]
    public void AppDataBackupPathsExposeAppDataLocations()
    {
        AppDataPaths.ResetForTests();
        var paths = new AppDataBackupPaths();
        Assert.Equal(AppDataPaths.Database, paths.Database);
        Assert.Equal(AppDataPaths.Backups, paths.DefaultBackupDirectory);
        paths.EnsureDirectories();
        Assert.True(Directory.Exists(AppDataPaths.Root));
        Assert.True(Directory.Exists(AppDataPaths.Config));
    }

    [Fact]
    public void BatchApplyResultReportsSkippedPastPlans()
    {
        Assert.True(new BatchApplyResult(1, [new DateOnly(2026, 1, 1)]).HasSkippedPastPlans);
        Assert.False(new BatchApplyResult(1, []).HasSkippedPastPlans);
    }

    [Fact]
    public void EntityDefaultsExposeCreatedUpdatedAndNotes()
    {
        var holiday = new Holiday { CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch };
        Assert.Equal(DateTimeOffset.UnixEpoch, holiday.CreatedAt);
        Assert.Equal(DateTimeOffset.UnixEpoch, holiday.UpdatedAt);

        var classification = new DayClassification { Id = 9, Note = "note" };
        Assert.Equal(9, classification.Id);
        Assert.Equal("note", classification.Note);

        Assert.Equal(3, new PresencePlan { Id = 3 }.Id);
        Assert.Equal(4, new MonthlySnapshot { Id = 4 }.Id);

        var outcome = new DayOutcome(new DateOnly(2026, 6, 1), true, false, null, AbsenceType.Vacation,
            false, false, false, false, false, true, "Trabalho remoto");
        Assert.Equal(AbsenceType.Vacation, outcome.Absence);
        Assert.True(outcome.IsRemoteWork);
        Assert.Equal("Trabalho remoto", outcome.Reason);
    }

    [Fact]
    public async Task BackupSchedulerInvokesBackupAndSurvivesFailures()
    {
        var backup = new CountingBackupService { ThrowOnCreate = true };
        var scheduler = new BackupScheduler(backup, NullLogger<BackupScheduler>.Instance)
        {
            Period = TimeSpan.FromMilliseconds(30)
        };

        using var cts = new CancellationTokenSource();
        await scheduler.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (backup.Calls == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(backup.Calls > 0);
        cts.Cancel();
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task BackupSchedulerCompletesWhenCancelledDuringWait()
    {
        var backup = new CountingBackupService();
        var scheduler = new BackupScheduler(backup, NullLogger<BackupScheduler>.Instance)
        {
            Period = TimeSpan.FromHours(24)
        };
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await scheduler.StartAsync(cts.Token);
        await scheduler.StopAsync(CancellationToken.None);
        Assert.Equal(0, backup.Calls);
    }

    [Fact]
    public async Task RepositoryCoversSettingsMergeHolidayAndRestorePaths()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var repository = harness.Repository;
        var db = harness.Db;

        var settings = await db.Settings.AsNoTracking().SingleAsync();
        settings.TargetPercent = 50m;
        var networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        networks.Add(new PresenceNetwork { Ssid = "HOME", IsActive = true, CountsAsPresence = true });
        await repository.UpdateSettingsAsync(settings, networks);

        networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        var home = networks.Single(n => n.Ssid == "HOME");
        home.CountsAsPresence = false;
        await repository.UpdateSettingsAsync(settings, networks);

        var duplicate = new PresenceNetwork { Ssid = "home", IsActive = true, CountsAsPresence = true };
        await repository.UpdateSettingsAsync(settings, [.. networks.Where(n => n.Ssid != "HOME"), duplicate]);

        var future = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
        while (future.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            future = future.AddDays(1);
        await repository.ApplyBatchAsync([future], BatchAction.PlanPresence);
        Assert.Contains(await db.Plans.AsNoTracking().Select(p => p.Date).ToListAsync(), d => d == future);
        await repository.ApplyBatchAsync([future], BatchAction.PlanPresence);

        await repository.SaveHolidayAsync(new Holiday
        {
            Date = new DateOnly(2026, 8, 15), Name = "Novo", Scope = HolidayScope.Custom, IsActive = true
        });
        var created = (await repository.GetHolidaysAsync(2026)).Single(h => h.Name == "Novo");
        Assert.Equal(HolidaySource.Manual, created.Source);

        await repository.MergeSynchronizedHolidaysAsync(
        [
            new Holiday
            {
                Date = created.Date, Name = "Remoto", Scope = HolidayScope.Custom,
                Source = HolidaySource.Synchronized, IsActive = true
            },
            new Holiday
            {
                Date = new DateOnly(2026, 8, 16), Name = "Só remoto", Scope = HolidayScope.National,
                Source = HolidaySource.Synchronized, IsActive = true
            }
        ]);
        Assert.Contains((await repository.GetHolidaysAsync(2026)).Where(h => h.Date == created.Date),
            h => h.Source == HolidaySource.Manual);

        await repository.RefreshAfterRestoreAsync();

        await repository.MergeSynchronizedHolidaysAsync(
        [
            new Holiday
            {
                Date = new DateOnly(2026, 8, 16), Name = "Só remoto atualizado", Scope = HolidayScope.National,
                Source = HolidaySource.Synchronized, IsActive = true
            }
        ]);
        Assert.Contains(await repository.GetHolidaysAsync(2026),
            h => h.Date == new DateOnly(2026, 8, 16) && h.Name == "Só remoto atualizado");

        var past = DateOnly.FromDateTime(DateTime.Today).AddDays(-2);
        while (past.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            past = past.AddDays(-1);
        db.Plans.Add(new PresencePlan { Date = past, CreatedAt = DateTimeOffset.Now });
        await db.SaveChangesAsync();
        await repository.ApplyBatchAsync([past], BatchAction.PlanPresence);
        Assert.DoesNotContain(await db.Plans.AsNoTracking().Select(p => p.Date).ToListAsync(), d => d == past);

        var classifyDate = new DateOnly(2026, 9, 10);
        await repository.ApplyBatchAsync([classifyDate], BatchAction.Vacation);
        await repository.ApplyBatchAsync([classifyDate], BatchAction.DayOff);
        Assert.Equal(AbsenceType.DayOff,
            (await db.Classifications.AsNoTracking().SingleAsync(c => c.Date == classifyDate)).Type);

        await db.MonthlySnapshots.ExecuteDeleteAsync();
        settings = await db.Settings.AsNoTracking().SingleAsync();
        networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        await repository.UpdateSettingsAsync(settings, networks);
        Assert.Contains(await db.MonthlySnapshots.AsNoTracking().ToListAsync(),
            s => s.Year == DateTime.Now.Year && s.Month == DateTime.Now.Month);
    }

    [Fact]
    public async Task CreateBackupSurfacesFailuresInsideTry()
    {
        var root = Path.Combine(Path.GetTempPath(), "PresenceTrackerCoverage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        var paths = new TempBackupPaths(root);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                         new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                         {
                             DataSource = paths.Database, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate
                         }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Dummy (Id INTEGER);";
            await command.ExecuteNonQueryAsync();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var service = new SqliteBackupService(NullLogger<SqliteBackupService>.Instance, paths);
        await Assert.ThrowsAnyAsync<Exception>(() => service.CreateBackupAsync());

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(root, true); } catch { /* ignore */ }
    }

    [Fact]
    public void EnsureIntegrityOkRejectsNonOkResults()
    {
        SqliteBackupService.EnsureIntegrityOk("ok");
        var ex = Assert.Throws<InvalidDataException>(() => SqliteBackupService.EnsureIntegrityOk("error"));
        Assert.Contains("corrompido", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => SqliteBackupService.EnsureIntegrityOk(null));
    }

    private sealed class TempBackupPaths(string root) : IBackupPaths
    {
        public string Database => Path.Combine(root, "presence.db");
        public string DefaultBackupDirectory => Path.Combine(root, "backups");
        public void EnsureDirectories()
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(DefaultBackupDirectory);
        }
    }

    private sealed class CountingBackupService : IDatabaseBackupService
    {
        public int Calls { get; private set; }
        public bool ThrowOnCreate { get; set; }

        public Task<string?> CreateBackupAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (ThrowOnCreate) throw new InvalidOperationException("boom");
            return Task.FromResult<string?>("ok");
        }

        public Task<string?> CreateBackupIfDueAsync(CancellationToken cancellationToken = default) =>
            CreateBackupAsync(cancellationToken);

        public Task<string?> RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}
