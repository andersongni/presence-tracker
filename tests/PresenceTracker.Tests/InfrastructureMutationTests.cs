using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PresenceTracker.Application;
using PresenceTracker.Domain;
using PresenceTracker.Infrastructure;
using PresenceTracker.Persistence;
using Serilog.Core;
using Serilog.Events;

namespace PresenceTracker.Tests;

[Collection("AppDataPaths")]
public sealed class InfrastructureMutationTests
{
    [Fact]
    public void SetMinimumLevelUpdatesLevelSwitchOnlyWhenParseSucceeds()
    {
        var field = typeof(AppLogging).GetField("LevelSwitch", BindingFlags.NonPublic | BindingFlags.Static);
        var levelSwitch = (LoggingLevelSwitch)field!.GetValue(null)!;

        AppLogging.SetMinimumLevel("Warning");
        Assert.Equal(LogEventLevel.Warning, levelSwitch.MinimumLevel);

        AppLogging.SetMinimumLevel("verbose");
        Assert.Equal(LogEventLevel.Verbose, levelSwitch.MinimumLevel);

        AppLogging.SetMinimumLevel("not-a-level");
        Assert.Equal(LogEventLevel.Verbose, levelSwitch.MinimumLevel);

        AppLogging.SetMinimumLevel("Information");
    }

    [Fact]
    public void CreateLoggerWritesRollingFileUnderAppDataLogs()
    {
        AppDataPaths.ResetForTests();
        var logger = AppLogging.CreateLogger();
        const string marker = "infra-mutation-log-marker-7f3a";
        logger.Information(marker);
        if (logger is IDisposable disposable)
            disposable.Dispose();

        Assert.True(Directory.Exists(AppDataPaths.Logs));
        var files = Directory.GetFiles(AppDataPaths.Logs, "app-*.log");
        Assert.NotEmpty(files);
        Assert.Contains(files, path => File.ReadAllText(path).Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CombinedProviderKeepsLocalWhenRemoteUsesDifferentScopeOnSameDate()
    {
        var date = new DateOnly(2026, 1, 25);
        var remote = new FakeScopedRemote([
            new Holiday
            {
                Date = date, Name = "Remoto estadual", Scope = HolidayScope.State,
                Source = HolidaySource.Synchronized
            }
        ]);
        var combined = new CombinedHolidayProvider(new LocalHolidayProvider(), remote);

        var holidays = await combined.GetHolidaysAsync(2026);

        Assert.Contains(holidays, h => h.Date == date && h.Scope == HolidayScope.Municipal);
        Assert.Contains(holidays, h => h.Date == date && h.Scope == HolidayScope.State && h.Name == "Remoto estadual");
    }

    [Fact]
    public async Task CombinedProviderOrdersMergedHolidaysByDateAscending()
    {
        var remote = new FakeScopedRemote([
            new Holiday
            {
                Date = new DateOnly(2026, 3, 1), Name = "Março", Scope = HolidayScope.State,
                Source = HolidaySource.Synchronized
            }
        ]);
        var holidays = await new CombinedHolidayProvider(new LocalHolidayProvider(), remote).GetHolidaysAsync(2026);

        var dates = holidays.Select(h => h.Date).ToArray();
        Assert.Equal(dates.OrderBy(d => d), dates);
    }

    [Fact]
    public async Task BrasilApiProviderTrimsNamesMapsNationalAndThrowsOnHttpError()
    {
        var okHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                [{"date":"2026-01-01","name":"  Ano Novo  ","type":"national"}]
                """, Encoding.UTF8, "application/json")
        });
        var okProvider = new BrasilApiHolidayProvider(new HttpClient(okHandler));
        var ok = await okProvider.GetHolidaysAsync(2026);
        Assert.Single(ok);
        Assert.Equal("Ano Novo", ok[0].Name);
        Assert.Equal(HolidayScope.National, ok[0].Scope);

        var failHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var failProvider = new BrasilApiHolidayProvider(new HttpClient(failHandler));
        await Assert.ThrowsAsync<HttpRequestException>(() => failProvider.GetHolidaysAsync(2026));
    }

    [Fact]
    public async Task BrasilApiProviderAcceptsEmptyJsonArray()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json")
        });
        var holidays = await new BrasilApiHolidayProvider(new HttpClient(handler)).GetHolidaysAsync(2026);
        Assert.Empty(holidays);
    }

    [Fact]
    public async Task BackupSchedulerKeepsTickingAfterBackupThrows()
    {
        var backup = new FlakyBackupService();
        var scheduler = new BackupScheduler(backup, NullLogger<BackupScheduler>.Instance)
        {
            Period = TimeSpan.FromMilliseconds(40)
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await scheduler.StartAsync(cts.Token);
        await Task.Delay(250);
        cts.Cancel();
        await scheduler.StopAsync(CancellationToken.None);
        Assert.True(backup.Calls >= 2);
    }

    private sealed class FakeScopedRemote(IReadOnlyList<Holiday> holidays) : IHolidayProvider
    {
        public Task<IReadOnlyList<Holiday>> GetHolidaysAsync(int year, CancellationToken cancellationToken = default) =>
            Task.FromResult(holidays);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FlakyBackupService : IDatabaseBackupService
    {
        public int Calls { get; private set; }

        public Task<string?> CreateBackupAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("fail");
        }

        public Task<string?> CreateBackupIfDueAsync(CancellationToken cancellationToken = default) =>
            CreateBackupAsync(cancellationToken);

        public Task<string?> RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}