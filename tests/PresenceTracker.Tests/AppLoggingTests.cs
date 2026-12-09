using PresenceTracker.Infrastructure;

namespace PresenceTracker.Tests;

[Collection("AppDataPaths")]
public sealed class AppLoggingTests
{
    [Theory]
    [InlineData("Debug")]
    [InlineData("warning")]
    [InlineData("ERROR")]
    public void SetMinimumLevelAcceptsValidLevelNames(string value)
    {
        AppLogging.SetMinimumLevel(value);
        AppLogging.SetMinimumLevel("Information");
    }

    [Fact]
    public void SetMinimumLevelIgnoresInvalidValues()
    {
        AppLogging.SetMinimumLevel("Information");
        AppLogging.SetMinimumLevel("not-a-level");
    }

    [Fact]
    public void CreateLoggerReturnsConfiguredLogger()
    {
        var logger = AppLogging.CreateLogger();
        Assert.NotNull(logger);
        if (logger is IDisposable disposable)
            disposable.Dispose();
    }
}