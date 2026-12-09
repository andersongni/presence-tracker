using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PresenceTracker.Application;
using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;
using PresenceTracker.Persistence;

namespace PresenceTracker.Tests;

public sealed class PersistenceMutationTests
{
    [Fact]
    public async Task ApplyBatchNoOpWhenDatesEmpty()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var before = await harness.Db.AttendanceEvents.CountAsync();
        await harness.Repository.ApplyBatchAsync([], BatchAction.ManualPresence);
        Assert.Equal(before, await harness.Db.AttendanceEvents.CountAsync());
    }

    [Fact]
    public async Task ManualPresenceDoesNotDuplicateActiveManualOnSameDay()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 6, 12);
        await harness.Repository.ApplyBatchAsync([date], BatchAction.ManualPresence);
        await harness.Repository.ApplyBatchAsync([date], BatchAction.ManualPresence);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(1, await harness.Db.AttendanceEvents.CountAsync(e =>
            e.Date == date && e.Source == AttendanceSource.Manual && e.Status == AttendanceStatus.Active));
    }

    [Fact]
    public async Task PlanPresenceSkipsWhenClassificationOrPlanAlreadyExists()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var classified = today.AddDays(1);
        var planned = today.AddDays(2);
        harness.Db.Classifications.Add(new DayClassification { Date = classified, Type = AbsenceType.DayOff });
        harness.Db.Plans.Add(new PresencePlan { Date = planned, CreatedAt = DateTimeOffset.Now });
        await harness.Db.SaveChangesAsync();

        await harness.Repository.ApplyBatchAsync([classified, planned], BatchAction.PlanPresence);
        harness.Db.ChangeTracker.Clear();

        Assert.Equal(1, await harness.Db.Plans.CountAsync(p => p.Date == planned));
        Assert.DoesNotContain(await harness.Db.Plans.AsNoTracking().ToListAsync(), p => p.Date == classified);
    }

    [Fact]
    public async Task UpdateSettingsRemovesNetworksByIdAndMatchesSsidCaseInsensitively()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var settings = await db.Settings.AsNoTracking().SingleAsync();
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var home = new PresenceNetwork { Ssid = "home", IsActive = true, CountsAsPresence = true };
        await harness.Repository.UpdateSettingsAsync(settings, [home], removedNetworkIds: [corp.Id]);
        db.ChangeTracker.Clear();

        var networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(networks, n => n.Id == corp.Id);
        Assert.Contains(networks, n => n.Ssid == "home");
    }

    [Fact]
    public async Task UpdateSettingsUpdatesExistingNetworkByIdAndSnapshotValues()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var settings = await db.Settings.AsNoTracking().SingleAsync();
        settings.TargetPercent = 55m;
        settings.WorkingDays = WorkingDays.Monday | WorkingDays.Wednesday;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.Ssid = "OFFICE";
        corp.CountsAsPresence = true;
        await harness.Repository.UpdateSettingsAsync(settings, [corp]);
        db.ChangeTracker.Clear();

        Assert.Equal("OFFICE", (await db.PresenceNetworks.SingleAsync()).Ssid);
        var snapshot = await db.MonthlySnapshots.SingleAsync(s => s.Year == DateTime.Now.Year && s.Month == DateTime.Now.Month);
        Assert.Equal(55m, snapshot.TargetPercent);
        Assert.Equal(WorkingDays.Monday | WorkingDays.Wednesday, snapshot.WorkingDays);
    }

    [Fact]
    public async Task RegisterNetworkChangeCreatesUnknownNetworkWithoutAttendanceWhenNotConfigured()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "GUEST", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();

        Assert.Contains(await harness.Db.PresenceNetworks.AsNoTracking().ToListAsync(), n => n.Ssid == "GUEST");
        Assert.Empty(await harness.Db.AttendanceEvents.Where(e => e.Date == DateOnly.FromDateTime(when.LocalDateTime)).ToListAsync());
    }

    [Fact]
    public async Task RegisterNetworkChangeCreatesAttendanceOnlyForQualifyingActiveNetworks()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));

        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "  corp  ", NetworkEventType.Connected));
        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when.AddMinutes(1), "id", "Wi-Fi", "corp", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();

        Assert.Equal(1, await db.AttendanceEvents.CountAsync(e => e.Source == AttendanceSource.Automatic));
    }

    [Fact]
    public async Task RegisterNetworkChangeIgnoresDisconnectedEvents()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));

        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "CORP", NetworkEventType.Disconnected));
        harness.Db.ChangeTracker.Clear();

        Assert.Empty(await db.AttendanceEvents.ToListAsync());
        Assert.Single(await db.NetworkEvents.ToListAsync());
    }

    [Fact]
    public async Task SetAttendanceStatusUpdatesAutomaticPresence()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "CORP", NetworkEventType.Connected));
        var auto = await db.AttendanceEvents.SingleAsync(e => e.Source == AttendanceSource.Automatic);

        await harness.Repository.SetAttendanceStatusAsync(auto.Id, AttendanceStatus.Excluded);
        harness.Db.ChangeTracker.Clear();

        Assert.Equal(AttendanceStatus.Excluded, (await db.AttendanceEvents.SingleAsync()).Status);
    }

    [Fact]
    public async Task SaveHolidayInsertsNewManualHolidayAndTrimsNameOnUpdate()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 12, 24);
        var created = new Holiday { Date = date, Name = "Véspera", Scope = HolidayScope.Custom, IsActive = true };
        await harness.Repository.SaveHolidayAsync(created);
        harness.Db.ChangeTracker.Clear();
        var stored = await harness.Db.Holidays.SingleAsync(h => h.Date == date && h.Scope == HolidayScope.Custom);
        Assert.Equal(HolidaySource.Manual, stored.Source);

        stored.Name = "  Véspera de Natal  ";
        await harness.Repository.SaveHolidayAsync(stored);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal("Véspera de Natal", (await harness.Db.Holidays.SingleAsync(h => h.Id == stored.Id)).Name);
    }

    [Fact]
    public async Task DeleteHolidayMissingIdIsHarmless()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var count = await harness.Db.Holidays.CountAsync();
        await harness.Repository.DeleteHolidayAsync(123_456);
        Assert.Equal(count, await harness.Db.Holidays.CountAsync());
    }

    [Fact]
    public async Task MergeSynchronizedUpdatesExistingScopeAndSkipsManualDates()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var manualDate = new DateOnly(2026, 5, 1);
        await harness.Repository.SaveHolidayAsync(new Holiday
        {
            Date = manualDate, Name = "Manual", Scope = HolidayScope.National, IsActive = true
        });
        var existingDate = new DateOnly(2026, 8, 16);
        await harness.Repository.MergeSynchronizedHolidaysAsync([
            new Holiday
            {
                Date = existingDate, Name = "Original", Scope = HolidayScope.State,
                Source = HolidaySource.Synchronized, IsActive = true
            }
        ]);
        await harness.Repository.MergeSynchronizedHolidaysAsync([
            new Holiday
            {
                Date = manualDate, Name = "Remoto", Scope = HolidayScope.National,
                Source = HolidaySource.Synchronized, IsActive = true
            },
            new Holiday
            {
                Date = existingDate, Name = "Atualizado", Scope = HolidayScope.State,
                Source = HolidaySource.Synchronized, IsActive = true
            }
        ]);
        harness.Db.ChangeTracker.Clear();

        Assert.Contains(await harness.Db.Holidays.AsNoTracking().ToListAsync(),
            h => h.Date == manualDate && h.Name == "Manual");
        Assert.Contains(await harness.Db.Holidays.AsNoTracking().ToListAsync(),
            h => h.Date == existingDate && h.Name == "Atualizado");
    }

    [Fact]
    public async Task LoadMonthCreatesSnapshotForRequestedMonthAndFiltersDateRange()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        harness.Db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = new DateOnly(2026, 5, 31), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
        });
        harness.Db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = new DateOnly(2026, 6, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
        });
        harness.Db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = new DateOnly(2026, 7, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
        });
        await harness.Db.SaveChangesAsync();

        var month = await harness.Repository.LoadMonthAsync(2026, 6);
        Assert.Single(month.AttendanceEvents);
        Assert.Equal(new DateOnly(2026, 6, 1), month.AttendanceEvents[0].Date);
        Assert.Equal(2026, month.Snapshot.Year);
        Assert.Equal(6, month.Snapshot.Month);
    }

    [Fact]
    public async Task CreateBackupIfDueReturnsNullForInvalidIntervalHours()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync(intervalHours: 0);
        var service = fixture.CreateService();
        Assert.Null(await service.CreateBackupIfDueAsync());
    }

    [Fact]
    public async Task RestoreBackupThrowsWhenFileMissing()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync();
        var service = fixture.CreateService();
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            service.RestoreBackupAsync(Path.Combine(fixture.Root, "missing.ptbackup")));
    }

    [Fact]
    public async Task BackupUsesCustomFolderFromSettingsAndNullColumnDefaults()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync();
        var custom = Path.Combine(fixture.Root, "custom-backups");
        await fixture.SetBackupFolderAsync(custom, retention: null, intervalHours: null);
        var service = fixture.CreateService();

        var path = await service.CreateBackupAsync();
        Assert.NotNull(path);
        Assert.StartsWith(custom, path!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InitializeDoesNotDuplicateSettingsOrHolidaysWhenAlreadySeeded()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TrackerDbContext>().UseSqlite(connection).Options;
        var db = new TrackerDbContext(options);
        var repository = new EfTrackerRepository(db, new LocalHolidayProvider());
        await db.Database.MigrateAsync();
        db.Settings.Add(new TrackerSettings { TargetPercent = 33m });
        db.Holidays.Add(new Holiday
        {
            Date = new DateOnly(2026, 1, 1), Name = "Seed", Scope = HolidayScope.National,
            Source = HolidaySource.System, IsActive = true
        });
        await db.SaveChangesAsync();

        await repository.InitializeAsync();
        db.ChangeTracker.Clear();

        Assert.Equal(1, await db.Settings.CountAsync());
        Assert.Equal(33m, (await db.Settings.SingleAsync()).TargetPercent);
        Assert.Equal(1, await db.Holidays.CountAsync());
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task ManualActivePresenceBlocksAdditionalAutomaticForSameDay()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        var localDate = DateOnly.FromDateTime(when.LocalDateTime);
        db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = localDate, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
        });
        await db.SaveChangesAsync();

        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "CORP", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();

        Assert.Equal(1, await db.AttendanceEvents.CountAsync(e => e.Date == localDate));
        Assert.DoesNotContain(await db.AttendanceEvents.AsNoTracking().ToListAsync(),
            e => e.Source == AttendanceSource.Automatic);
    }

    [Fact]
    public async Task ExcludedAutomaticPresenceBlocksAnotherAutomaticForSameDay()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        var localDate = DateOnly.FromDateTime(when.LocalDateTime);
        db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = localDate, Source = AttendanceSource.Automatic, Status = AttendanceStatus.Excluded
        });
        await db.SaveChangesAsync();

        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "CORP", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();

        Assert.Equal(1, await db.AttendanceEvents.CountAsync(e => e.Date == localDate));
    }

    [Fact]
    public async Task UpdateSettingsAssignsIdsForNewlyInsertedNetworks()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var settings = await harness.Db.Settings.AsNoTracking().SingleAsync();
        var incoming = new PresenceNetwork { Ssid = "LAB", IsActive = true, CountsAsPresence = false };
        await harness.Repository.UpdateSettingsAsync(settings, [incoming]);
        Assert.NotEqual(0, incoming.Id);
    }

    [Fact]
    public async Task ApplyBatchUpdatesExistingClassificationType()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 6, 15);
        await harness.Repository.ApplyBatchAsync([date], BatchAction.Vacation);
        await harness.Repository.ApplyBatchAsync([date], BatchAction.NonWorkingDay);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(AbsenceType.NonWorkingDay,
            (await harness.Db.Classifications.SingleAsync(c => c.Date == date)).Type);
    }

    [Fact]
    public async Task RestoreDefaultsRemovesPlanOnlyWhenNoClassification()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        harness.Db.Plans.Add(new PresencePlan { Date = today, CreatedAt = DateTimeOffset.Now });
        await harness.Db.SaveChangesAsync();
        await harness.Repository.ApplyBatchAsync([today], BatchAction.RestoreDefaults);
        harness.Db.ChangeTracker.Clear();
        Assert.Empty(await harness.Db.Plans.ToListAsync());
    }

    [Fact]
    public async Task RegisterNetworkChangeIgnoresBlankSsidOnConnect()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "id", "Wi-Fi", "   ", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();
        Assert.Empty(await harness.Db.AttendanceEvents.ToListAsync());
        Assert.DoesNotContain(await harness.Db.PresenceNetworks.AsNoTracking().ToListAsync(), n => n.Ssid == "");
    }

    [Fact]
    public async Task SaveHolidayUpdatesRowFoundById()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var holiday = (await harness.Repository.GetHolidaysAsync(2026)).First();
        holiday.Name = "Renomeado";
        await harness.Repository.SaveHolidayAsync(holiday);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal("Renomeado", (await harness.Db.Holidays.SingleAsync(h => h.Id == holiday.Id)).Name);
    }

    [Fact]
    public async Task RefreshAfterRestoreClearsChangeTrackerAndMigrates()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        harness.Db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = new DateOnly(2026, 6, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
        });
        await harness.Db.SaveChangesAsync();
        await harness.Repository.RefreshAfterRestoreAsync();
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(1, await harness.Db.AttendanceEvents.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task CreateBackupIfDueRejectsIntervalAboveMax()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync(intervalHours: 721);
        Assert.Null(await fixture.CreateService().CreateBackupIfDueAsync());
    }

    [Fact]
    public async Task BackupSettingsFallBackWhenSettingsRowIsMissing()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync();
        SqliteConnection.ClearAllPools();
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.Paths.Database, Mode = SqliteOpenMode.ReadWrite
        }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Settings;";
            await command.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var path = await fixture.CreateService().CreateBackupAsync();
        Assert.NotNull(path);
        Assert.StartsWith(fixture.Paths.DefaultBackupDirectory, path!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidateBackupWrapsSqliteExceptionAsInvalidData()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync();
        var path = Path.Combine(fixture.Root, "bad.ptbackup");
        await File.WriteAllTextAsync(path, "garbage");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.CreateService().RestoreBackupAsync(path));
    }

    [Fact]
    public async Task RetentionClampKeepsAtLeastOneBackupWhenConfiguredLow()
    {
        await using var fixture = await BackupFixture.CreateInitializedAsync(retention: 1);
        var service = fixture.CreateService();
        for (var i = 0; i < 2; i++)
        {
            var path = await service.CreateBackupAsync();
            Assert.NotNull(path);
            File.SetCreationTimeUtc(path!, DateTime.UtcNow.AddMinutes(i));
            await Task.Delay(5);
        }

        var files = Directory.GetFiles(fixture.Paths.DefaultBackupDirectory, "presence-*");
        Assert.Single(files);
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

    private sealed class BackupFixture : IAsyncDisposable
    {
        private BackupFixture(TestBackupPaths paths) { Paths = paths; Root = Path.GetDirectoryName(paths.Database)!; }

        public TestBackupPaths Paths { get; }
        public string Root { get; }

        public static async Task<BackupFixture> CreateInitializedAsync(int retention = 30, int intervalHours = 24)
        {
            var root = Path.Combine(Path.GetTempPath(), "pt-persist-mut", Guid.NewGuid().ToString("N"));
            var paths = new TestBackupPaths(root);
            paths.EnsureDirectories();
            var options = new DbContextOptionsBuilder<TrackerDbContext>()
                .UseSqlite($"Data Source={paths.Database}")
                .Options;
            await using (var db = new TrackerDbContext(options))
            {
                var repository = new EfTrackerRepository(db, new LocalHolidayProvider());
                await repository.InitializeAsync();
                var settings = await db.Settings.SingleAsync();
                settings.BackupRetentionCount = retention;
                settings.BackupIntervalHours = intervalHours;
                settings.BackupFolder = paths.DefaultBackupDirectory;
                await db.SaveChangesAsync();
            }
            SqliteConnection.ClearAllPools();
            return new BackupFixture(paths);
        }

        public async Task SetBackupFolderAsync(string folder, int? retention, int? intervalHours)
        {
            SqliteConnection.ClearAllPools();
            var options = new DbContextOptionsBuilder<TrackerDbContext>()
                .UseSqlite($"Data Source={Paths.Database}")
                .Options;
            await using var db = new TrackerDbContext(options);
            var settings = await db.Settings.SingleAsync();
            settings.BackupFolder = folder;
            if (retention.HasValue) settings.BackupRetentionCount = retention.Value;
            if (intervalHours.HasValue) settings.BackupIntervalHours = intervalHours.Value;
            await db.SaveChangesAsync();
            SqliteConnection.ClearAllPools();
        }

        public SqliteBackupService CreateService() =>
            new(NullLogger<SqliteBackupService>.Instance, Paths);

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), true); }
            catch { /* ignore */ }
            return ValueTask.CompletedTask;
        }
    }
}