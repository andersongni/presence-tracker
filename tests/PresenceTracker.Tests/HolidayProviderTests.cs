using System.Net;
using System.Text;
using PresenceTracker.Application;
using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;

namespace PresenceTracker.Tests;

public sealed class HolidayProviderTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public async Task LocalCalendarContainsNationalStateAndSaoPauloMunicipalHolidays()
    {
        var provider = new LocalHolidayProvider();
        foreach (var year in new[] { 2026, 2027 })
        {
            var holidays = await provider.GetHolidaysAsync(year);
            Assert.Contains(holidays, h => h.Date == D(year, 1, 1) && h.Scope == HolidayScope.National);
            Assert.Contains(holidays, h => h.Date == D(year, 7, 9) && h.Scope == HolidayScope.State);
            Assert.Contains(holidays, h => h.Date == D(year, 1, 25) && h.Scope == HolidayScope.Municipal);
        }
    }

    [Theory]
    [InlineData(1899)]
    [InlineData(2200)]
    public async Task LocalHolidayProviderRejectsYearOutsideSupportedRange(int year)
    {
        var provider = new LocalHolidayProvider();
        var ex = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.GetHolidaysAsync(year));
        Assert.Equal("year", ex.ParamName);
    }

    [Fact]
    public async Task CombinedProviderPrefersSynchronizedOverLocalForSameDateAndScope()
    {
        var date = D(2026, 9, 7);
        var remote = new FakeHolidayProvider([
            new Holiday { Date = date, Name = "Remoto", Scope = HolidayScope.National, Source = HolidaySource.Synchronized }
        ]);
        var combined = new CombinedHolidayProvider(new LocalHolidayProvider(), remote);

        var holidays = await combined.GetHolidaysAsync(2026);
        var match = holidays.Where(h => h.Date == date && h.Scope == HolidayScope.National).ToArray();
        Assert.Single(match);
        Assert.Equal("Remoto", match[0].Name);
        Assert.Equal(HolidaySource.Synchronized, match[0].Source);
    }

    [Fact]
    public async Task CombinedProviderMergesDistinctDatesFromBothSources()
    {
        var localOnly = D(2026, 1, 25);
        var remoteOnly = D(2026, 3, 15);
        var remote = new FakeHolidayProvider([
            new Holiday { Date = remoteOnly, Name = "Extra", Scope = HolidayScope.State, Source = HolidaySource.Synchronized }
        ]);
        var combined = new CombinedHolidayProvider(new LocalHolidayProvider(), remote);

        var holidays = await combined.GetHolidaysAsync(2026);
        Assert.Contains(holidays, h => h.Date == localOnly);
        Assert.Contains(holidays, h => h.Date == remoteOnly && h.Name == "Extra");
    }

    [Fact]
    public async Task BrasilApiProviderFiltersMoveableFeastsAndMapsRegionalScope()
    {
        var json = """
            [
              {"date":"2026-02-17","name":"Carnaval","type":"national"},
              {"date":"2026-04-03","name":"Paixão de Cristo","type":"national"},
              {"date":"2026-06-04","name":"Corpus Christi","type":"national"},
              {"date":"2026-07-09","name":"Revolução Constitucionalista","type":"regional"},
              {"date":"2026-09-07","name":"Independência do Brasil","type":"national"}
            ]
            """;
        var provider = CreateBrasilApiProvider(json);

        var holidays = await provider.GetHolidaysAsync(2026);

        Assert.DoesNotContain(holidays, h => h.Name.Contains("Carnaval", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(holidays, h => h.Name.Contains("Paixão", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(holidays, h => h.Name.Contains("Corpus", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(holidays, h => h.Date == D(2026, 7, 9) && h.Scope == HolidayScope.State);
        Assert.Contains(holidays, h => h.Date == D(2026, 9, 7) && h.Scope == HolidayScope.National);
    }

    [Theory]
    [InlineData(1899)]
    [InlineData(2200)]
    public async Task BrasilApiProviderRejectsInvalidYear(int year)
    {
        var provider = CreateBrasilApiProvider("[]");
        var ex = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.GetHolidaysAsync(year));
        Assert.Equal("year", ex.ParamName);
    }

    [Fact]
    public async Task BrasilApiProviderThrowsWhenResponseBodyIsNull()
    {
        var provider = CreateBrasilApiProvider("null");
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetHolidaysAsync(2026));
    }

    private static BrasilApiHolidayProvider CreateBrasilApiProvider(string jsonBody)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        });
        return new BrasilApiHolidayProvider(new HttpClient(handler) { BaseAddress = new Uri("https://brasilapi.com.br/") });
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}