using PresenceTracker.Domain;

namespace PresenceTracker.Tests;

/// <summary>Focused assertions for relational boundaries and exact metric math (mutation testing).</summary>
public sealed class PresenceCalculatorMutationTests
{
    private readonly PresenceCalculator calculator = new();
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void ValidateTargetAcceptsOnePercent()
    {
        PresenceCalculator.ValidateTarget(1m);
        var juneWeekdays = 22;
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 1m, WorkingDays.Weekdays,
            [], [], [], []);
        Assert.Equal((int)decimal.Ceiling(juneWeekdays * 1m / 100m), result.TargetDays);
    }

    [Theory]
    [InlineData(2026, 6, 1, (int)WorkingDays.Monday, true)]
    [InlineData(2026, 6, 2, (int)WorkingDays.Tuesday, true)]
    [InlineData(2026, 6, 3, (int)WorkingDays.Wednesday, true)]
    [InlineData(2026, 6, 4, (int)WorkingDays.Thursday, true)]
    [InlineData(2026, 6, 5, (int)WorkingDays.Friday, true)]
    [InlineData(2026, 6, 6, (int)WorkingDays.Saturday, true)]
    [InlineData(2026, 6, 7, (int)WorkingDays.Sunday, true)]
    [InlineData(2026, 6, 7, (int)WorkingDays.Weekdays, false)]
    [InlineData(2026, 6, 1, (int)WorkingDays.None, false)]
    public void IsConfiguredWorkdayMatchesEachFlagIncludingSundayDefault(
        int year, int month, int day, int maskBits, bool expected)
    {
        var mask = (WorkingDays)maskBits;
        Assert.Equal(expected, PresenceCalculator.IsConfiguredWorkday(D(year, month, day), mask));
    }

    [Fact]
    public void CalculateMonth_ExactCoreCountersForMidMonthSnapshot()
    {
        const decimal target = 40m;
        var today = D(2026, 6, 3);
        var attendance = new[]
        {
            new AttendanceEvent { Date = D(2026, 6, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };

        var result = calculator.CalculateMonth(2026, 6, today, target, WorkingDays.Weekdays,
            [], [], attendance, []);

        Assert.Equal(22, result.EligibleWorkingDays);
        Assert.Equal(2, result.ElapsedWorkingDays);
        Assert.Equal(1, result.RealizedDays);
        Assert.Equal(1, result.RealizedThroughToday);
        Assert.Equal(9, result.TargetDays);
        Assert.Equal(8, result.DaysNeeded);
        Assert.Equal(20, result.DaysRemaining);
        Assert.Equal(50m, result.CurrentPacePercent);
        Assert.Equal(100m * 1m / 22m, result.MonthlyPercent);
        Assert.False(result.TargetReached);
        Assert.False(result.TargetReachableByPlan);
    }

    [Fact]
    public void FuturePresenceIncreasesRealizedButNotRealizedThroughTodayOrElapsedDenominator()
    {
        var today = D(2026, 6, 3);
        var attendance = new[]
        {
            new AttendanceEvent { Date = D(2026, 6, 18), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], attendance, []);

        Assert.Equal(1, result.RealizedDays);
        Assert.Equal(0, result.RealizedThroughToday);
        Assert.Equal(2, result.ElapsedWorkingDays);
        Assert.Equal(0m, result.CurrentPacePercent);
    }

    [Fact]
    public void TodayWithPresenceAddsExactlyOneToElapsedAndRealizedThroughToday()
    {
        var today = D(2026, 6, 3);
        var attendance = new[]
        {
            new AttendanceEvent { Date = today, Source = AttendanceSource.Automatic, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], attendance, []);

        Assert.Equal(3, result.ElapsedWorkingDays);
        Assert.Equal(1, result.RealizedDays);
        Assert.Equal(1, result.RealizedThroughToday);
        Assert.Equal(100m * 1m / 3m, result.CurrentPacePercent);
    }

    [Fact]
    public void DaysNeededClampsToZeroWhenRealizedMeetsTarget()
    {
        var today = D(2026, 6, 30);
        var attendance = new[] { 1, 2, 3, 4, 5, 8, 9, 10, 11 }
            .Select(day => new AttendanceEvent
            {
                Date = D(2026, 6, day),
                Source = AttendanceSource.Manual,
                Status = AttendanceStatus.Active
            })
            .ToArray();
        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], attendance, []);

        Assert.Equal(9, result.TargetDays);
        Assert.Equal(9, result.RealizedDays);
        Assert.Equal(0, result.DaysNeeded);
        Assert.True(result.TargetReached);
    }

    [Fact]
    public void PlannedDaysRequireFutureOrTodayWithoutPresence()
    {
        var today = D(2026, 6, 3);
        var plans = new[]
        {
            new PresencePlan { Date = D(2026, 6, 1) },
            new PresencePlan { Date = D(2026, 6, 3) },
            new PresencePlan { Date = D(2026, 6, 9) }
        };
        var attendance = new[]
        {
            new AttendanceEvent { Date = D(2026, 6, 9), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], attendance, plans);

        Assert.Equal(1, result.PlannedDays);
        Assert.Equal(1, result.RealizedDays);
        var projectedDays = Math.Min(result.EligibleWorkingDays, result.RealizedDays + result.PlannedDays);
        Assert.Equal(100m * projectedDays / result.EligibleWorkingDays, result.ProjectedPercent);
        Assert.Equal(projectedDays >= result.TargetDays, result.TargetReachableByPlan);
    }

    [Fact]
    public void ProjectedPercentCapsAtOneHundredWhenRealizedPlusPlannedExceedEligible()
    {
        var today = D(2026, 6, 1);
        var plans = Enumerable.Range(1, 30)
            .Select(day => D(2026, 6, day))
            .Where(date => PresenceCalculator.IsConfiguredWorkday(date, WorkingDays.Weekdays) && date != today)
            .Select(date => new PresencePlan { Date = date })
            .ToArray();
        var attendance = new[]
        {
            new AttendanceEvent { Date = today, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, today, 100m, WorkingDays.Weekdays,
            [], [], attendance, plans);

        Assert.Equal(21, result.PlannedDays);
        Assert.Equal(100m, result.ProjectedPercent);
        Assert.True(result.TargetReachableByPlan);
    }

    [Fact]
    public void PastEligibleDaysWithoutAttendanceDoNotIncreaseDaysRemaining()
    {
        var today = D(2026, 6, 10);
        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], [], []);

        Assert.Equal(7, result.ElapsedWorkingDays);
        Assert.Equal(15, result.DaysRemaining);
    }

    [Fact]
    public void LastClassificationForSameDateWinsForEligibility()
    {
        var date = D(2026, 6, 4);
        var classifications = new[]
        {
            new DayClassification { Date = date, Type = AbsenceType.Vacation },
            new DayClassification { Date = date, Type = AbsenceType.DayOff }
        };
        var attendance = new[]
        {
            new AttendanceEvent { Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 40m, WorkingDays.Weekdays,
            [], classifications, attendance, []);

        Assert.Equal(21, result.EligibleWorkingDays);
        Assert.Equal(0, result.RealizedDays);
    }

    [Fact]
    public void ActiveHolidayDictionaryPrefersManualSourceWhenDatesCollide()
    {
        var date = D(2026, 6, 10);
        var holidays = new[]
        {
            new Holiday { Date = date, Name = "Sistema", Source = HolidaySource.System, IsActive = true },
            new Holiday { Date = date, Name = "Manual", Source = HolidaySource.Manual, IsActive = true }
        };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 40m, WorkingDays.Weekdays,
            holidays, [], [], []);

        Assert.Equal(21, result.EligibleWorkingDays);
    }

    [Fact]
    public void TargetDaysUseCeilingNotFloorOnPartialPercent()
    {
        var workingDaysMask = WorkingDays.Monday | WorkingDays.Tuesday | WorkingDays.Wednesday;
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 34m, workingDaysMask,
            [], [], [], []);

        Assert.Equal(14, result.EligibleWorkingDays);
        Assert.Equal(5, result.TargetDays);
    }

    [Theory]
    [InlineData(AttendanceSource.Manual)]
    [InlineData(AttendanceSource.Automatic)]
    public void EvaluateDayValidPresenceReasonAndFlags(AttendanceSource source)
    {
        var date = D(2026, 6, 2);
        var events = new[]
        {
            new AttendanceEvent { Date = date, Source = source, Status = AttendanceStatus.Active }
        };
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, null, null, events, false, D(2026, 6, 10));

        Assert.True(outcome.CountsAsPresence);
        Assert.Equal("Presença válida", outcome.Reason);
        Assert.Equal(source == AttendanceSource.Manual, outcome.HasManualAttendance);
        Assert.Equal(source == AttendanceSource.Automatic, outcome.HasAutomaticAttendance);
        Assert.False(outcome.IsRemoteWork);
    }

    [Fact]
    public void NonActiveManualAttendanceDoesNotCountAsPresence()
    {
        var date = D(2026, 6, 2);
        var events = new[]
        {
            new AttendanceEvent { Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Excluded }
        };
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, null, null, events, false, D(2026, 6, 10));

        Assert.False(outcome.HasManualAttendance);
        Assert.False(outcome.CountsAsPresence);
    }

    [Fact]
    public void SimpleMonthlyAverageUsesArithmeticMeanNotMedian()
    {
        Assert.Equal(40m, PresenceCalculator.SimpleMonthlyAverage([10m, 40m, 70m]));
    }

    [Fact]
    public void MonthlyPercentCapsAtOneHundredWhenAllEligibleDaysHavePresence()
    {
        var today = D(2026, 6, 30);
        var attendance = new List<AttendanceEvent>();
        for (var day = 1; day <= 30; day++)
        {
            var date = D(2026, 6, day);
            if (!PresenceCalculator.IsConfiguredWorkday(date, WorkingDays.Weekdays))
                continue;
            attendance.Add(new AttendanceEvent
            {
                Date = date,
                Source = AttendanceSource.Manual,
                Status = AttendanceStatus.Active
            });
        }

        var result = calculator.CalculateMonth(2026, 6, today, 40m, WorkingDays.Weekdays,
            [], [], attendance, []);

        Assert.Equal(22, result.RealizedDays);
        Assert.Equal(100m, result.MonthlyPercent);
    }
}