using Microsoft.EntityFrameworkCore;
using PresenceTracker.Application;
using PresenceTracker.Domain;

namespace PresenceTracker.Tests;

public sealed class PersistenceIntegrationTests
{
    [Fact]
    public async Task MigrationSeedsDefaultsAndPersistsNetworkEventsAndBatchChanges()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;

        var config = await db.Settings.SingleAsync();
        Assert.Equal(40m, config.TargetPercent);
        Assert.Equal(WorkingDays.Weekdays, config.WorkingDays);
        Assert.Equal(10, config.WifiCheckIntervalMinutes);
        Assert.Contains(await db.PresenceNetworks.ToListAsync(), n => n.Ssid == "CORP" && n.IsActive);
        Assert.Contains(await db.Holidays.ToListAsync(), h => h.Date == new DateOnly(2026, 7, 9) && h.Scope == HolidayScope.State);

        var corp = await db.PresenceNetworks.SingleAsync(n => n.Ssid == "CORP");
        corp.CountsAsPresence = true;
        await db.SaveChangesAsync();

        var time = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.FromHours(-3));
        await repository.RegisterNetworkChangeAsync(new NetworkChange(time, "wifi-1", "Wi-Fi", "corp", NetworkEventType.Connected));
        await repository.RegisterNetworkChangeAsync(new NetworkChange(time.AddMinutes(2), "wifi-1", "Wi-Fi", "CORP", NetworkEventType.Connected));
        await repository.RegisterNetworkChangeAsync(new NetworkChange(time.AddHours(1), "wifi-1", "Wi-Fi", "HOME", NetworkEventType.Connected));
        var month = await repository.LoadMonthAsync(2026, 6);
        Assert.Equal(3, month.NetworkEvents.Count);
        // CORP counts as presence; repeated same-day CORP connects do not create a second attendance.
        Assert.Equal(1, month.AttendanceEvents.Count(e => e.Source == AttendanceSource.Automatic));
        Assert.Equal(1, new PresenceCalculator().CalculateMonth(2026, 6, new DateOnly(2026, 6, 1), 40m,
            month.Snapshot.WorkingDays, month.Holidays, month.Classifications, month.AttendanceEvents, month.Plans).RealizedDays);

        await repository.ApplyBatchAsync(
            new[] { new DateOnly(2026, 6, 2), new DateOnly(2026, 6, 3) }, BatchAction.Vacation);
        month = await repository.LoadMonthAsync(2026, 6);
        Assert.Equal(2, month.Classifications.Count(c => c.Type == AbsenceType.Vacation));

        var auto = month.AttendanceEvents.First(e => e.Source == AttendanceSource.Automatic);
        await repository.SetAttendanceStatusAsync(auto.Id, AttendanceStatus.Excluded);
        month = await repository.LoadMonthAsync(2026, 6);
        Assert.Contains(month.AttendanceEvents, e => e.Id == auto.Id && e.Status == AttendanceStatus.Excluded);
    }

    [Fact]
    public async Task ManualHolidayOverridesSynchronizedValueForTheSameDate()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var repository = harness.Repository;

        var date = new DateOnly(2026, 9, 7);
        var original = (await repository.GetHolidaysAsync(2026)).First(h => h.Date == date && h.Scope == HolidayScope.National);
        original.Name = "Independência corrigida";
        await repository.SaveHolidayAsync(original);
        await repository.MergeSynchronizedHolidaysAsync(new[]
        {
            new Holiday { Date = date, Name = "Nome remoto", Scope = HolidayScope.National, Source = HolidaySource.Synchronized }
        });

        var result = (await repository.GetHolidaysAsync(2026)).Where(h => h.Date == date).ToArray();
        Assert.Contains(result, h => h.Name == "Independência corrigida" && h.Source == HolidaySource.Manual);
        Assert.DoesNotContain(result, h => h.Name == "Nome remoto");
    }

    [Fact]
    public async Task UpdateSettingsPersistsWifiCheckInterval()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;

        var settings = await db.Settings.AsNoTracking().SingleAsync();
        settings.WifiCheckIntervalMinutes = 15;
        var networks = await db.PresenceNetworks.AsNoTracking().ToListAsync();
        await repository.UpdateSettingsAsync(settings, networks);

        db.ChangeTracker.Clear();
        Assert.Equal(15, (await db.Settings.SingleAsync()).WifiCheckIntervalMinutes);
    }

    [Fact]
    public async Task PastPlansAreClearedAndCannotBeCreated()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;

        var today = DateOnly.FromDateTime(DateTime.Today);
        var past = today.AddDays(-1);
        var future = today.AddDays(1);
        db.Plans.AddRange(
            new PresencePlan { Date = past, CreatedAt = DateTimeOffset.Now },
            new PresencePlan { Date = today, CreatedAt = DateTimeOffset.Now },
            new PresencePlan { Date = future, CreatedAt = DateTimeOffset.Now });
        await db.SaveChangesAsync();

        await repository.ClearPlansBeforeAsync(today);
        db.ChangeTracker.Clear();
        var remaining = await db.Plans.AsNoTracking().Select(plan => plan.Date).ToListAsync();
        Assert.DoesNotContain(past, remaining);
        Assert.Contains(today, remaining);
        Assert.Contains(future, remaining);

        await repository.ApplyBatchAsync([past], BatchAction.PlanPresence);
        db.ChangeTracker.Clear();
        Assert.DoesNotContain(await db.Plans.AsNoTracking().Select(plan => plan.Date).ToListAsync(), date => date == past);

        var service = new TrackerService(repository, new PresenceCalculator());
        var month = await service.GetMonthAsync(past.Year, past.Month, today);
        var pastDay = month.Days.First(day => day.Outcome.Date == past);
        Assert.False(pastDay.Outcome.IsPlanned);
    }

    [Theory]
    [InlineData(BatchAction.DayOff, AbsenceType.DayOff)]
    [InlineData(BatchAction.Holiday, AbsenceType.Holiday)]
    [InlineData(BatchAction.NonWorkingDay, AbsenceType.NonWorkingDay)]
    public async Task ApplyBatchCreatesClassificationsForAbsenceActions(BatchAction action, AbsenceType expected)
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var repository = harness.Repository;
        var date = new DateOnly(2026, 6, 4);

        await repository.ApplyBatchAsync([date], action);
        harness.Db.ChangeTracker.Clear();

        var classification = await harness.Db.Classifications.SingleAsync(c => c.Date == date);
        Assert.Equal(expected, classification.Type);
    }

    [Fact]
    public async Task ManualPresenceAddsActiveManualEventAndClearsPlan()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;
        var date = new DateOnly(2026, 6, 5);
        db.Plans.Add(new PresencePlan { Date = date, CreatedAt = DateTimeOffset.Now });
        await db.SaveChangesAsync();

        await repository.ApplyBatchAsync([date], BatchAction.ManualPresence);
        db.ChangeTracker.Clear();

        Assert.DoesNotContain(await db.Plans.AsNoTracking().ToListAsync(), p => p.Date == date);
        Assert.Contains(await db.AttendanceEvents.AsNoTracking().ToListAsync(),
            e => e.Date == date && e.Source == AttendanceSource.Manual && e.Status == AttendanceStatus.Active);
    }

    [Fact]
    public async Task RestoreDefaultsRemovesManualMarksAndReactivatesExcludedAutomatic()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;
        var date = new DateOnly(2026, 6, 6);
        db.Classifications.Add(new DayClassification { Date = date, Type = AbsenceType.Vacation });
        db.AttendanceEvents.Add(new AttendanceEvent { Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active });
        db.AttendanceEvents.Add(new AttendanceEvent { Date = date, Source = AttendanceSource.Automatic, Status = AttendanceStatus.Excluded });
        await db.SaveChangesAsync();

        await repository.ApplyBatchAsync([date], BatchAction.RestoreDefaults);
        db.ChangeTracker.Clear();

        Assert.Empty(await db.Classifications.Where(c => c.Date == date).ToListAsync());
        Assert.Empty(await db.AttendanceEvents.Where(e => e.Date == date && e.Source == AttendanceSource.Manual).ToListAsync());
        Assert.Contains(await db.AttendanceEvents.Where(e => e.Date == date).ToListAsync(),
            e => e.Source == AttendanceSource.Automatic && e.Status == AttendanceStatus.Active);
    }

    [Fact]
    public async Task DeleteHolidayAsyncRemovesExistingRow()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var repository = harness.Repository;
        var holiday = (await repository.GetHolidaysAsync(2026)).First();

        await repository.DeleteHolidayAsync(holiday.Id);
        harness.Db.ChangeTracker.Clear();

        Assert.DoesNotContain(await harness.Db.Holidays.AsNoTracking().ToListAsync(), h => h.Id == holiday.Id);
    }

    [Fact]
    public async Task ResetToFactoryDefaultsClearsTransactionalDataAndReseedsSettings()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;
        db.AttendanceEvents.Add(new AttendanceEvent { Date = new DateOnly(2026, 6, 1), Source = AttendanceSource.Manual });
        db.Classifications.Add(new DayClassification { Date = new DateOnly(2026, 6, 2), Type = AbsenceType.DayOff });
        await db.SaveChangesAsync();

        await repository.ResetToFactoryDefaultsAsync();
        db.ChangeTracker.Clear();

        Assert.Empty(await db.AttendanceEvents.ToListAsync());
        Assert.Empty(await db.Classifications.ToListAsync());
        Assert.Equal(40m, (await db.Settings.SingleAsync()).TargetPercent);
        Assert.Contains(await db.Holidays.ToListAsync(), h => h.Date.Year == DateTime.Today.Year);
    }

    [Fact]
    public async Task SetAttendanceStatusRejectsMissingAutomaticPresence()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var repository = harness.Repository;

        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            repository.SetAttendanceStatusAsync(999_999, AttendanceStatus.Excluded));
        Assert.Contains("não encontrada", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetAttendanceStatusRejectsManualPresenceChanges()
    {
        await using var harness = await SqliteTestHarness.CreateAsync();
        var db = harness.Db;
        var repository = harness.Repository;
        var manual = new AttendanceEvent { Date = new DateOnly(2026, 6, 8), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active };
        db.AttendanceEvents.Add(manual);
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.SetAttendanceStatusAsync(manual.Id, AttendanceStatus.Excluded));
        Assert.Contains("automáticas", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
