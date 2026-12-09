using PresenceTracker.Domain;

namespace PresenceTracker.Tests;

public sealed class PresenceCalculatorTests
{
    private readonly PresenceCalculator calculator = new();
    private static DateOnly D(int year, int month, int day) => new(year, month, day);
    private static IReadOnlyList<Holiday> NoHolidays => [];
    private static IReadOnlyList<DayClassification> NoClassifications => [];
    private static IReadOnlyList<AttendanceEvent> NoAttendance => [];
    private static IReadOnlyList<PresencePlan> NoPlans => [];

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(60)]
    public void TargetDaysUseCeilingForQuickTargets(decimal target)
    {
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), target, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal((int)decimal.Ceiling(result.EligibleWorkingDays * target / 100m), result.TargetDays);
        Assert.InRange(result.MonthlyPercent, 0, 100);
    }

    [Fact]
    public void WholeNumberTargetUsesCeilingAndDoesNotRoundDown()
    {
        var holidays = new[] { new Holiday { Date = D(2026, 6, 1), Name = "Feriado 1", IsActive = true }, new Holiday { Date = D(2026, 6, 2), Name = "Feriado 2", IsActive = true } };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 60m, WorkingDays.Weekdays,
            holidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(12, result.TargetDays);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100.1)]
    [InlineData(101)]
    [InlineData(59.9)]
    public void RejectsInvalidTargets(decimal target) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PresenceCalculator.ValidateTarget(target));

    [Fact]
    public void AcceptsOneHundredPercent()
    {
        PresenceCalculator.ValidateTarget(100m);
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 100m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(result.EligibleWorkingDays, result.TargetDays);
    }

    [Fact]
    public void CurrentDayDoesNotEnterElapsedDenominatorBeforeAnOutcome()
    {
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 2), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(1, result.ElapsedWorkingDays);
        Assert.Equal(0, result.RealizedDays);
    }

    [Fact]
    public void AttendanceMakesCurrentDayCountOnceEvenWithMultipleAutomaticEvents()
    {
        var events = new[]
        {
            new AttendanceEvent { Date = D(2026, 6, 2), Source = AttendanceSource.Automatic, Status = AttendanceStatus.Active },
            new AttendanceEvent { Date = D(2026, 6, 2), Source = AttendanceSource.Automatic, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 2), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, events, NoPlans);
        Assert.Equal(1, result.RealizedDays);
        Assert.Equal(2, result.ElapsedWorkingDays);
    }

    [Fact]
    public void ExcludedAutomaticPresenceRemainsAnEventButDoesNotCount()
    {
        var attendance = new[]
        {
            new AttendanceEvent { Id = 1, Date = D(2026, 6, 1), Source = AttendanceSource.Automatic, Status = AttendanceStatus.Excluded }
        };
        var outcome = calculator.EvaluateDay(D(2026, 6, 1), WorkingDays.Weekdays, null, null, attendance, false, D(2026, 6, 2));
        Assert.False(outcome.CountsAsPresence);
        Assert.True(outcome.HasExcludedAutomaticAttendance);
        Assert.False(outcome.IsRemoteWork);
    }

    [Fact]
    public void ManualAndAutomaticAttendanceAreDeduplicatedAndRespectAbsencePrecedence()
    {
        var date = D(2026, 6, 1);
        var today = D(2026, 6, 2);
        var events = new[]
        {
            new AttendanceEvent { Date = date, Source = AttendanceSource.Automatic, Status = AttendanceStatus.Active },
            new AttendanceEvent { Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var holiday = new Holiday { Date = date, Name = "Corpus Christi", IsActive = true };
        Assert.False(calculator.EvaluateDay(date, WorkingDays.Weekdays, holiday, null, events, false, today).CountsAsPresence);
        var vacation = new DayClassification { Date = date, Type = AbsenceType.Vacation };
        Assert.False(calculator.EvaluateDay(date, WorkingDays.Weekdays, null, vacation, events, false, today).CountsAsPresence);
        Assert.True(calculator.EvaluateDay(date, WorkingDays.Weekdays, null, null, events, false, today).CountsAsPresence);
    }

    [Fact]
    public void PastWorkdayWithoutPresenceIsRemoteWork()
    {
        var date = D(2026, 6, 1);
        var today = D(2026, 6, 3);
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, null, null, NoAttendance, false, today);
        Assert.True(outcome.IsRemoteWork);
        Assert.False(outcome.CountsAsPresence);
        Assert.Equal("Trabalho remoto", outcome.Reason);
    }

    [Fact]
    public void TodayAndFutureWorkdaysWithoutPresenceAreNotRemoteWork()
    {
        var today = D(2026, 6, 3);
        var todayOutcome = calculator.EvaluateDay(today, WorkingDays.Weekdays, null, null, NoAttendance, false, today);
        var futureOutcome = calculator.EvaluateDay(D(2026, 6, 4), WorkingDays.Weekdays, null, null, NoAttendance, false, today);
        Assert.False(todayOutcome.IsRemoteWork);
        Assert.Equal("Sem presença registrada", todayOutcome.Reason);
        Assert.False(futureOutcome.IsRemoteWork);
    }

    [Theory]
    [InlineData(AbsenceType.Vacation)]
    [InlineData(AbsenceType.DayOff)]
    [InlineData(AbsenceType.Holiday)]
    [InlineData(AbsenceType.NonWorkingDay)]
    public void EveryManualAbsenceExcludesTheDate(AbsenceType type)
    {
        var date = D(2026, 6, 1);
        var result = calculator.CalculateMonth(2026, 6, date, 40m, WorkingDays.Weekdays,
            NoHolidays, new[] { new DayClassification { Date = date, Type = type } },
            new[] { new AttendanceEvent { Date = date, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active } }, NoPlans);
        Assert.Equal(21, result.EligibleWorkingDays);
        Assert.Equal(0, result.RealizedDays);
    }

    [Fact]
    public void PlansProjectFuturePresenceAndDoNotDuplicateActualPresence()
    {
        var actualDate = D(2026, 6, 1);
        var planDate = D(2026, 6, 2);
        var actual = new[] { new AttendanceEvent { Date = actualDate, Source = AttendanceSource.Manual, Status = AttendanceStatus.Active } };
        var plans = new[] { new PresencePlan { Date = actualDate }, new PresencePlan { Date = planDate } };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, actual, plans);
        Assert.Equal(1, result.RealizedDays);
        Assert.Equal(1, result.PlannedDays);
        Assert.True(result.ProjectedPercent > result.MonthlyPercent);
    }

    [Fact]
    public void PastPlansDoNotCountTowardProjection()
    {
        var plans = new[]
        {
            new PresencePlan { Date = D(2026, 6, 1) },
            new PresencePlan { Date = D(2026, 6, 3) }
        };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 2), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, NoAttendance, plans);
        Assert.Equal(1, result.PlannedDays);
    }

    [Fact]
    public void NonWorkdaysAndExclusionsAffectMonthAndYearBoundaries()
    {
        var date = D(2026, 12, 31);
        Assert.False(PresenceCalculator.IsConfiguredWorkday(D(2027, 1, 2), WorkingDays.Weekdays));
        var holiday = new Holiday { Date = date, Name = "Ano Novo", IsActive = true };
        var result = calculator.CalculateMonth(2026, 12, date, 40m, WorkingDays.Weekdays,
            new[] { holiday }, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(22, result.EligibleWorkingDays);
    }

    [Fact]
    public void HistoricalAverageIsSimpleAndEmptyHistoryIsZero()
    {
        Assert.Equal(40m, PresenceCalculator.SimpleMonthlyAverage(new[] { 40m, 50m, 30m }));
        Assert.Equal(0m, PresenceCalculator.SimpleMonthlyAverage([]));
    }

    [Fact]
    public void SaturdayCountsAsEligibleWhenConfiguredAsWorkday()
    {
        var saturday = D(2026, 6, 6);
        Assert.True(PresenceCalculator.IsConfiguredWorkday(saturday, WorkingDays.Saturday));
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 7), 40m, WorkingDays.Saturday,
            NoHolidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(4, result.EligibleWorkingDays);
    }

    [Fact]
    public void MonthWithNoEligibleWorkdaysYieldsZeroPercentages()
    {
        var holidays = Enumerable.Range(1, 30)
            .Select(day => new Holiday { Date = D(2026, 6, day), Name = $"F{day}", IsActive = true })
            .ToArray();
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 1), 40m, WorkingDays.Weekdays,
            holidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(0, result.EligibleWorkingDays);
        Assert.Equal(0m, result.MonthlyPercent);
        Assert.Equal(0m, result.ProjectedPercent);
        Assert.Equal(0m, result.CurrentPacePercent);
    }

    [Fact]
    public void InactiveHolidaysDoNotReduceEligibleDays()
    {
        var holiday = new Holiday { Date = D(2026, 6, 1), Name = "Inativo", IsActive = false };
        var withInactive = calculator.CalculateMonth(2026, 6, D(2026, 6, 2), 40m, WorkingDays.Weekdays,
            new[] { holiday }, NoClassifications, NoAttendance, NoPlans);
        var without = calculator.CalculateMonth(2026, 6, D(2026, 6, 2), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, NoAttendance, NoPlans);
        Assert.Equal(without.EligibleWorkingDays, withInactive.EligibleWorkingDays);
    }

    [Theory]
    [InlineData(AbsenceType.Vacation, "Férias")]
    [InlineData(AbsenceType.DayOff, "Day off")]
    [InlineData(AbsenceType.Holiday, "Feriado / não trabalhado")]
    [InlineData(AbsenceType.NonWorkingDay, "Dia não trabalhado")]
    public void AbsenceLabelMapsEveryClassificationType(AbsenceType type, string expected)
    {
        Assert.Equal(expected, PresenceCalculator.AbsenceLabel(type));
        var date = D(2026, 6, 3);
        var classification = new DayClassification { Date = date, Type = type };
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, null, classification, NoAttendance, false, D(2026, 6, 10));
        Assert.Equal(expected, outcome.Reason);
    }

    [Fact]
    public void PlannedFutureDayWithoutPresenceUsesPlannedReason()
    {
        var date = D(2026, 6, 15);
        var today = D(2026, 6, 10);
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, null, null, NoAttendance, isPlanned: true, today);
        Assert.False(outcome.IsRemoteWork);
        Assert.Equal("Planejado, ainda sem resultado", outcome.Reason);
    }

    [Fact]
    public void HolidayReasonTakesPrecedenceOverRemoteOrPlanned()
    {
        var date = D(2026, 6, 1);
        var today = D(2026, 6, 10);
        var holiday = new Holiday { Date = date, Name = "Teste", IsActive = true };
        var outcome = calculator.EvaluateDay(date, WorkingDays.Weekdays, holiday, null, NoAttendance, isPlanned: true, today);
        Assert.Equal("Feriado", outcome.Reason);
        Assert.False(outcome.IsRemoteWork);
    }

    [Fact]
    public void NonConfiguredDayUsesNonWorkdayReason()
    {
        var sunday = D(2026, 6, 7);
        var outcome = calculator.EvaluateDay(sunday, WorkingDays.Weekdays, null, null, NoAttendance, false, D(2026, 6, 10));
        Assert.False(outcome.IsWorkingDay);
        Assert.Equal("Dia não configurado como útil", outcome.Reason);
    }

    [Fact]
    public void CurrentPaceUsesRealizedThroughTodayOverFullMonth()
    {
        var events = new[]
        {
            new AttendanceEvent { Date = D(2026, 6, 1), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active },
            new AttendanceEvent { Date = D(2026, 6, 2), Source = AttendanceSource.Manual, Status = AttendanceStatus.Active }
        };
        var result = calculator.CalculateMonth(2026, 6, D(2026, 6, 3), 40m, WorkingDays.Weekdays,
            NoHolidays, NoClassifications, events, NoPlans);
        Assert.Equal(2, result.RealizedThroughToday);
        Assert.True(result.CurrentPacePercent > 0m);
    }
}








