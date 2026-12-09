using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;

namespace PresenceTracker.Tests;

public sealed class LocalHolidayProviderMutationTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    public static TheoryData<int, DateOnly, DateOnly> MovableFeastYears => new()
    {
        { 2024, D(2024, 3, 29), D(2024, 5, 30) },
        { 2025, D(2025, 4, 18), D(2025, 6, 19) },
        { 2026, D(2026, 4, 3), D(2026, 6, 4) },
        { 2027, D(2027, 3, 26), D(2027, 5, 27) }
    };

    [Theory]
    [MemberData(nameof(MovableFeastYears))]
    public async Task EasterDerivedHolidaysMatchComputedDates(int year, DateOnly goodFriday, DateOnly corpusChristi)
    {
        var holidays = await new LocalHolidayProvider().GetHolidaysAsync(year);

        Assert.Contains(holidays, h =>
            h.Date == goodFriday && h.Name == "Sexta-feira Santa" && h.Scope == HolidayScope.Municipal);
        Assert.Contains(holidays, h =>
            h.Date == corpusChristi && h.Name == "Corpus Christi" && h.Scope == HolidayScope.Municipal);
    }

    [Fact]
    public async Task LocalProviderReturnsThirteenSystemHolidaysForTypicalYear()
    {
        var holidays = await new LocalHolidayProvider().GetHolidaysAsync(2026);

        Assert.Equal(13, holidays.Count);
        Assert.All(holidays, h =>
        {
            Assert.Equal(HolidaySource.System, h.Source);
            Assert.True(h.IsActive);
        });
    }

    [Fact]
    public async Task LocalProviderIncludesAllFixedNationalAndRegionalEntriesFor2026()
    {
        var holidays = await new LocalHolidayProvider().GetHolidaysAsync(2026);
        var byDate = holidays.ToDictionary(h => (h.Date, h.Scope));

        Assert.Equal("Confraternização Universal", byDate[(D(2026, 1, 1), HolidayScope.National)].Name);
        Assert.Equal("Tiradentes", byDate[(D(2026, 4, 21), HolidayScope.National)].Name);
        Assert.Equal("Dia do Trabalho", byDate[(D(2026, 5, 1), HolidayScope.National)].Name);
        Assert.Equal("Independência do Brasil", byDate[(D(2026, 9, 7), HolidayScope.National)].Name);
        Assert.Equal("Nossa Senhora Aparecida", byDate[(D(2026, 10, 12), HolidayScope.National)].Name);
        Assert.Equal("Finados", byDate[(D(2026, 11, 2), HolidayScope.National)].Name);
        Assert.Equal("Proclamação da República", byDate[(D(2026, 11, 15), HolidayScope.National)].Name);
        Assert.Equal("Dia da Consciência Negra", byDate[(D(2026, 11, 20), HolidayScope.National)].Name);
        Assert.Equal("Natal", byDate[(D(2026, 12, 25), HolidayScope.National)].Name);
        Assert.Equal("Aniversário da cidade de São Paulo", byDate[(D(2026, 1, 25), HolidayScope.Municipal)].Name);
        Assert.Equal("Revolução Constitucionalista de 1932", byDate[(D(2026, 7, 9), HolidayScope.State)].Name);
    }

    [Theory]
    [InlineData(1900)]
    [InlineData(2199)]
    public async Task LocalProviderAcceptsInclusiveYearBoundaries(int year)
    {
        var holidays = await new LocalHolidayProvider().GetHolidaysAsync(year);
        Assert.Equal(13, holidays.Count);
    }
}