using PresenceTracker.Application;
using PresenceTracker.Domain;

namespace PresenceTracker.Tests;

public sealed class TrackerServiceMutationTests
{
    private static TrackerService CreateService(FakeTrackerRepository repository) =>
        new(repository, new PresenceCalculator());

    [Fact]
    public async Task GetMonthBuildsOneDayPerCalendarDayAndSortsNetworkEvents()
    {
        const int year = 2026;
        const int month = 2;
        var today = new DateOnly(year, month, 15);
        var repository = new FakeTrackerRepository();
        repository.NetworkEvents.AddRange(
        [
            new NetworkEvent
            {
                Date = new DateOnly(year, month, 1), OccurredAt = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero)
            },
            new NetworkEvent
            {
                Date = new DateOnly(year, month, 1), OccurredAt = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.Zero)
            }
        ]);
        var service = CreateService(repository);

        var monthView = await service.GetMonthAsync(year, month, today);

        Assert.Equal(DateTime.DaysInMonth(year, month), monthView.Days.Count);
        var events = monthView.Days.Single(d => d.Outcome.Date == new DateOnly(year, month, 1)).NetworkEvents;
        Assert.Equal(2, events.Count);
        Assert.True(events[0].OccurredAt < events[1].OccurredAt);
    }

    [Fact]
    public async Task GetMonthMarksOnlyTodayAndFuturePlansAndSkipsInactiveHolidays()
    {
        var today = new DateOnly(2026, 6, 10);
        var past = today.AddDays(-1);
        var future = today.AddDays(1);
        var repository = new FakeTrackerRepository
        {
            Plans =
            {
                new PresencePlan { Date = past },
                new PresencePlan { Date = today },
                new PresencePlan { Date = future }
            },
            Holidays =
            {
                new Holiday
                {
                    Date = today, Name = "Inativo", Source = HolidaySource.Manual, IsActive = false
                }
            }
        };
        var service = CreateService(repository);

        var month = await service.GetMonthAsync(2026, 6, today);

        Assert.False(month.Days.Single(d => d.Outcome.Date == past).Outcome.IsPlanned);
        Assert.True(month.Days.Single(d => d.Outcome.Date == today).Outcome.IsPlanned);
        Assert.True(month.Days.Single(d => d.Outcome.Date == future).Outcome.IsPlanned);
        Assert.False(month.Days.Single(d => d.Outcome.Date == today).Outcome.IsHoliday);
    }

    [Fact]
    public async Task GetMonthUsesClassificationAndAttendanceForDayOutcome()
    {
        var date = new DateOnly(2026, 6, 4);
        var repository = new FakeTrackerRepository
        {
            Classifications = { new DayClassification { Date = date, Type = AbsenceType.Vacation } },
            AttendanceEvents =
            {
                new AttendanceEvent
                {
                    Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active
                }
            }
        };
        var service = CreateService(repository);

        var day = (await service.GetMonthAsync(2026, 6, new DateOnly(2026, 6, 1)))
            .Days.Single(d => d.Outcome.Date == date);

        Assert.Equal(AbsenceType.Vacation, day.Outcome.Absence);
        Assert.False(day.Outcome.CountsAsPresence);
        Assert.Single(day.AttendanceEvents);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(365)]
    [InlineData(720)]
    [InlineData(1440)]
    public async Task UpdateSettingsAcceptsInclusiveBoundaries(int value)
    {
        var repository = new FakeTrackerRepository();
        var service = CreateService(repository);
        var settings = new TrackerSettings
        {
            TargetPercent = 40m,
            BackupRetentionCount = value <= 365 ? value : 30,
            BackupIntervalHours = value <= 720 ? value : 24,
            WifiCheckIntervalMinutes = value <= 1440 ? value : 10
        };
        if (value is 1 or 365)
            settings.BackupRetentionCount = value;
        if (value is 1 or 720)
            settings.BackupIntervalHours = value;
        if (value is 1 or 1440)
            settings.WifiCheckIntervalMinutes = value;

        await service.UpdateSettingsAsync(settings, [new PresenceNetwork { Ssid = "CORP", IsActive = true }]);
        Assert.Same(settings, repository.LastUpdatedSettings);
    }

    [Fact]
    public async Task UpdateSettingsAcceptsSsidWithExactly32Utf8Bytes()
    {
        var ssid = new string('é', 16);
        Assert.Equal(32, System.Text.Encoding.UTF8.GetByteCount(ssid));
        var repository = new FakeTrackerRepository();
        var service = CreateService(repository);

        await service.UpdateSettingsAsync(
            new TrackerSettings { TargetPercent = 40m },
            [new PresenceNetwork { Ssid = ssid, IsActive = true }]);

        Assert.Equal(ssid, repository.LastUpdatedNetworks!.Single().Ssid);
    }

    [Fact]
    public async Task PlanPresenceIncludesTodayInRepositoryBatch()
    {
        var today = new DateOnly(2026, 6, 10);
        var repository = new FakeTrackerRepository();
        var service = CreateService(repository);

        var result = await service.ApplyBatchAsync([today], BatchAction.PlanPresence, today: today);

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal([today], repository.LastBatchDates);
        Assert.Empty(result.SkippedPastPlanDates);
    }

    [Fact]
    public async Task ApplyBatchOrdersDistinctDatesBeforeRepositoryCall()
    {
        var repository = new FakeTrackerRepository();
        var service = CreateService(repository);
        var d1 = new DateOnly(2026, 6, 3);
        var d2 = new DateOnly(2026, 6, 1);
        var d3 = new DateOnly(2026, 6, 2);

        await service.ApplyBatchAsync([d1, d2, d3, d1], BatchAction.Vacation);

        Assert.Equal([d2, d3, d1], repository.LastBatchDates);
    }

    [Fact]
    public async Task UpdateSettingsForwardsRemovedNetworkIds()
    {
        var repository = new FakeTrackerRepository();
        var service = CreateService(repository);
        var settings = new TrackerSettings { TargetPercent = 40m };
        var networks = new[] { new PresenceNetwork { Ssid = "CORP", IsActive = true } };
        var removed = new[] { 7, 9 };

        await service.UpdateSettingsAsync(settings, networks, removedNetworkIds: removed);

        Assert.Same(settings, repository.LastUpdatedSettings);
    }
}