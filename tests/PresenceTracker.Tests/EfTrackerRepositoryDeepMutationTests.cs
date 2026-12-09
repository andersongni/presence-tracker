using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PresenceTracker.Persistence;
using PresenceTracker.Application;
using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;

namespace PresenceTracker.Tests;

public sealed class EfTrackerRepositoryDeepMutationTests
{
    [Fact]
    public async Task InitializeOnEmptyDatabaseSeedsDefaultSettingsCorpNetworkAndHolidayCatalog()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TrackerDbContext>()
            .UseSqlite(connection).Options;
        var db = new TrackerDbContext(options);
        await db.Database.MigrateAsync();
        Assert.False(await db.Settings.AnyAsync());
        var repository = new EfTrackerRepository(db, new LocalHolidayProvider());

        await repository.InitializeAsync();
        db.ChangeTracker.Clear();

        var settings = await db.Settings.SingleAsync();
        Assert.Equal(40m, settings.TargetPercent);
        Assert.Equal(WorkingDays.Weekdays, settings.WorkingDays);
        var corp = await db.PresenceNetworks.SingleAsync();
        Assert.Equal("CORP", corp.Ssid);
        Assert.True(corp.IsActive);
        Assert.False(corp.CountsAsPresence);
        Assert.Equal(26, await db.Holidays.CountAsync());
        var now = DateTime.Now;
        Assert.True(await db.MonthlySnapshots.AnyAsync(s => s.Year == now.Year && s.Month == now.Month));
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task InitializeSeedsCorpNetworkHolidaysForTwoYearsAndCurrentSnapshot()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        Assert.Single(networks);
        Assert.Equal("CORP", networks[0].Ssid);
        Assert.False(networks[0].CountsAsPresence);

        var years = await db.Holidays.AsNoTracking().Select(h => h.Date.Year).Distinct().OrderBy(y => y).ToListAsync();
        Assert.Equal([2026, 2027], years);
        Assert.Equal(13 * 2, await db.Holidays.CountAsync());

        var now = DateTime.Now;
        Assert.Contains(await db.MonthlySnapshots.AsNoTracking().ToListAsync(),
            s => s.Year == now.Year && s.Month == now.Month);
    }

    [Fact]
    public async Task LoadMonthReturnsNetworksOrderedBySsidAndFiltersEachCollectionByMonth()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        db.PresenceNetworks.AddRange(
            new PresenceNetwork { Ssid = "ZETA", IsActive = true, CountsAsPresence = false },
            new PresenceNetwork { Ssid = "ALPHA", IsActive = true, CountsAsPresence = false });
        db.AttendanceEvents.AddRange(
            new AttendanceEvent { Date = new DateOnly(2026, 5, 31), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active },
            new AttendanceEvent { Date = new DateOnly(2026, 6, 15), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active },
            new AttendanceEvent { Date = new DateOnly(2026, 7, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active });
        db.Holidays.Add(new Holiday
        {
            Date = new DateOnly(2026, 6, 20), Name = "Extra", Scope = HolidayScope.Custom,
            Source = HolidaySource.Manual, IsActive = true
        });
        db.Holidays.Add(new Holiday
        {
            Date = new DateOnly(2026, 5, 1), Name = "Out", Scope = HolidayScope.National,
            Source = HolidaySource.Manual, IsActive = true
        });
        await db.SaveChangesAsync();

        var month = await harness.Repository.LoadMonthAsync(2026, 6);
        Assert.Equal(["ALPHA", "CORP", "ZETA"], month.Networks.Select(n => n.Ssid).ToArray());
        Assert.Single(month.AttendanceEvents);
        Assert.Equal(new DateOnly(2026, 6, 15), month.AttendanceEvents[0].Date);
        Assert.Equal(2, month.Holidays.Count(h => h.Date.Month == 6));
        Assert.DoesNotContain(month.Holidays, h => h.Date == new DateOnly(2026, 5, 1));
    }

    [Fact]
    public async Task PlanPresenceOnPastDateRemovesExistingPlanWithoutAdding()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var past = DateOnly.FromDateTime(DateTime.Today).AddDays(-3);
        harness.Db.Plans.Add(new PresencePlan { Date = past, CreatedAt = DateTimeOffset.Now });
        await harness.Db.SaveChangesAsync();

        await harness.Repository.ApplyBatchAsync([past], BatchAction.PlanPresence);
        harness.Db.ChangeTracker.Clear();
        Assert.Empty(await harness.Db.Plans.ToListAsync());
    }

    [Fact]
    public async Task ManualPresenceAddsActiveEventWhenOnlyExcludedManualExists()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 6, 18);
        harness.Db.AttendanceEvents.Add(new AttendanceEvent
        {
            Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Excluded
        });
        await harness.Db.SaveChangesAsync();

        await harness.Repository.ApplyBatchAsync([date], BatchAction.ManualPresence);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(2, await harness.Db.AttendanceEvents.CountAsync(e => e.Date == date));
        Assert.Contains(await harness.Db.AttendanceEvents.AsNoTracking().ToListAsync(),
            e => e.Source == AttendanceSource.Manual && e.Status == AttendanceStatus.Active);
    }

    [Fact]
    public async Task UpdateSettingsCreatesMonthlySnapshotWhenCurrentMonthMissing()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        await db.MonthlySnapshots.ExecuteDeleteAsync();
        var settings = await db.Settings.AsNoTracking().SingleAsync();
        settings.TargetPercent = 72m;
        settings.WorkingDays = WorkingDays.Monday;
        var networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();

        await harness.Repository.UpdateSettingsAsync(settings, networks);
        db.ChangeTracker.Clear();

        var snapshot = await db.MonthlySnapshots.SingleAsync(s => s.Year == DateTime.Now.Year && s.Month == DateTime.Now.Month);
        Assert.Equal(72m, snapshot.TargetPercent);
        Assert.Equal(WorkingDays.Monday, snapshot.WorkingDays);
    }

    [Fact]
    public async Task EnsureSnapshotForNewMonthUsesLiveSettingsNotHardcodedDefaults()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var settings = await db.Settings.SingleAsync();
        settings.TargetPercent = 82m;
        settings.WorkingDays = WorkingDays.Friday;
        await db.SaveChangesAsync();

        var data = await harness.Repository.LoadMonthAsync(2031, 3);
        Assert.Equal(82m, data.Snapshot.TargetPercent);
        Assert.Equal(WorkingDays.Friday, data.Snapshot.WorkingDays);
        Assert.Equal(2031, data.Snapshot.Year);
        Assert.Equal(3, data.Snapshot.Month);
    }

    [Fact]
    public async Task GetHolidaysOrdersByDateAscending()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var holidays = await harness.Repository.GetHolidaysAsync(2026);
        var dates = holidays.Select(h => h.Date).ToArray();
        Assert.Equal(dates.OrderBy(d => d), dates);
    }

    [Fact]
    public async Task SaveHolidayWithIdZeroUpdatesManualRowOnSameDateAndScope()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var existing = await harness.Db.Holidays.AsNoTracking()
            .FirstAsync(h => h.Date == new DateOnly(2026, 9, 7) && h.Scope == HolidayScope.National);
        var incoming = new Holiday
        {
            Id = 0, Date = existing.Date, Name = "Substituído", Scope = existing.Scope, IsActive = true
        };
        await harness.Repository.SaveHolidayAsync(incoming);
        harness.Db.ChangeTracker.Clear();
        var row = await harness.Db.Holidays.SingleAsync(h => h.Date == existing.Date && h.Scope == existing.Scope);
        Assert.Equal("Substituído", row.Name);
        Assert.Equal(HolidaySource.Manual, row.Source);
    }

    [Fact]
    public async Task ResetToFactoryDefaultsReplacesTransactionalDataAndReseedsCoreRows()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        db.AttendanceEvents.Add(new AttendanceEvent { Date = new DateOnly(2026, 6, 1), Source = AttendanceSource.Manual });
        db.Classifications.Add(new DayClassification { Date = new DateOnly(2026, 6, 2), Type = AbsenceType.Vacation });
        db.PresenceNetworks.Add(new PresenceNetwork { Ssid = "TEMP", IsActive = true });
        await db.SaveChangesAsync();

        await harness.Repository.ResetToFactoryDefaultsAsync();
        db.ChangeTracker.Clear();

        Assert.Empty(await db.AttendanceEvents.ToListAsync());
        Assert.Empty(await db.Classifications.ToListAsync());
        Assert.Empty(await db.Plans.ToListAsync());
        Assert.Single(await db.PresenceNetworks.ToListAsync());
        Assert.Equal("CORP", (await db.PresenceNetworks.SingleAsync()).Ssid);
        Assert.Equal(40m, (await db.Settings.SingleAsync()).TargetPercent);
        var years = await db.Holidays.Select(h => h.Date.Year).Distinct().OrderBy(y => y).ToListAsync();
        Assert.Equal([DateTime.Today.Year, DateTime.Today.Year + 1], years);
    }

    [Fact]
    public async Task MergeSynchronizedSkipsDateWhenAnyManualHolidayExistsOnThatDate()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 10, 12);
        await harness.Repository.SaveHolidayAsync(new Holiday
        {
            Date = date, Name = "Manual municipal", Scope = HolidayScope.Municipal, IsActive = true
        });
        await harness.Repository.MergeSynchronizedHolidaysAsync([
            new Holiday
            {
                Date = date, Name = "Remoto estadual", Scope = HolidayScope.State,
                Source = HolidaySource.Synchronized, IsActive = true
            }
        ]);
        harness.Db.ChangeTracker.Clear();
        Assert.DoesNotContain(await harness.Db.Holidays.AsNoTracking().ToListAsync(),
            h => h.Date == date && h.Name == "Remoto estadual");
    }

    [Fact]
    public async Task LoadMonthIncludesLastDayOfMonthAndExcludesFirstDayOfNextMonth()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        harness.Db.Plans.AddRange(
            new PresencePlan { Date = new DateOnly(2026, 6, 30), CreatedAt = DateTimeOffset.Now },
            new PresencePlan { Date = new DateOnly(2026, 7, 1), CreatedAt = DateTimeOffset.Now });
        await harness.Db.SaveChangesAsync();
        var month = await harness.Repository.LoadMonthAsync(2026, 6);
        Assert.Contains(month.Plans, p => p.Date == new DateOnly(2026, 6, 30));
        Assert.DoesNotContain(month.Plans, p => p.Date == new DateOnly(2026, 7, 1));
    }

    [Fact]
    public async Task UpdateSettingsTrimsSsidWhenUpdatingExistingNetworkById()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var settings = await db.Settings.AsNoTracking().SingleAsync();
        var corp = await db.PresenceNetworks.SingleAsync();
        corp.Ssid = "  trimmed  ";
        corp.IsActive = false;
        await harness.Repository.UpdateSettingsAsync(settings, [corp]);
        db.ChangeTracker.Clear();
        var stored = await db.PresenceNetworks.SingleAsync();
        Assert.Equal("trimmed", stored.Ssid);
        Assert.False(stored.IsActive);
    }

    [Fact]
    public async Task RegisterNetworkChangeCreatesDiscoveredNetworkWithExpectedDefaults()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var when = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.FromHours(-3));
        await harness.Repository.RegisterNetworkChangeAsync(
            new NetworkChange(when, "if", "Wi-Fi", "DISCOVERED", NetworkEventType.Connected));
        harness.Db.ChangeTracker.Clear();
        var network = await harness.Db.PresenceNetworks.SingleAsync(n => n.Ssid == "DISCOVERED");
        Assert.True(network.IsActive);
        Assert.False(network.CountsAsPresence);
    }

    [Fact]
    public async Task MergeSynchronizedInsertsNewHolidayWhenScopeNotPresent()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var date = new DateOnly(2026, 11, 30);
        await harness.Repository.MergeSynchronizedHolidaysAsync([
            new Holiday
            {
                Date = date, Name = "Novo sincronizado", Scope = HolidayScope.Custom,
                Source = HolidaySource.Synchronized, IsActive = false
            }
        ]);
        harness.Db.ChangeTracker.Clear();
        var stored = await harness.Db.Holidays.SingleAsync(h => h.Date == date && h.Scope == HolidayScope.Custom);
        Assert.Equal("Novo sincronizado", stored.Name);
        Assert.False(stored.IsActive);
    }
}