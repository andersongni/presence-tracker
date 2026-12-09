using PresenceTracker.Application;

namespace PresenceTracker.Tests;

/// <summary>Assertions tuned for Stryker relational and boundary mutants in AppDataPaths.</summary>
[Collection("AppDataPaths")]
public sealed class AppDataPathsMutationTests : IDisposable
{
    public AppDataPathsMutationTests() => AppDataPaths.ResetForTests();

    public void Dispose() => AppDataPaths.ResetForTests();

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("yes", true)]
    [InlineData("on", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("no", false)]
    [InlineData("off", false)]
    public void ParseBoolRecognizesEachInstallToken(string token, bool expected)
    {
        WriteInstallIni($$"""
            [Install]
            StartWithWindows={{token}}
            ApplyDefaults={{token}}
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();
        Assert.NotNull(defaults);
        Assert.Equal(expected, defaults.StartWithWindows);
        Assert.Equal(expected, defaults.ApplyDefaults);
    }

    [Fact]
    public void BackupsAndLogsUseDefaultsWhenIniFoldersAreBlank()
    {
        WriteInstallIni("""
            [Install]
            LogsFolder=
            BackupsFolder=   
            StartWithWindows=1
            """);
        AppDataPaths.ResetForTests();

        Assert.Equal(Path.Combine(AppDataPaths.Root, "logs"), AppDataPaths.Logs);
        Assert.Equal(Path.Combine(AppDataPaths.Root, "backups"), AppDataPaths.Backups);
    }

    [Fact]
    public void LoadedIniIsNotReReadAfterFirstAccessUntilReset()
    {
        var firstLogs = Path.Combine(Path.GetTempPath(), $"pt-mut-logs-a-{Guid.NewGuid():N}");
        WriteInstallIni($"[Install]\nLogsFolder={firstLogs}");
        AppDataPaths.ResetForTests();
        Assert.Equal(Path.GetFullPath(firstLogs), AppDataPaths.Logs);

        var secondLogs = Path.Combine(Path.GetTempPath(), $"pt-mut-logs-b-{Guid.NewGuid():N}");
        WriteInstallIni($"[Install]\nLogsFolder={secondLogs}");
        Assert.Equal(Path.GetFullPath(firstLogs), AppDataPaths.Logs);
    }

    [Fact]
    public void WriteIniReplacesExistingKeyInsideInstallSection()
    {
        var initial = Path.Combine(Path.GetTempPath(), $"pt-mut-ini-{Guid.NewGuid():N}");
        WriteInstallIni($"""
            [Install]
            LogsFolder={initial}
            ApplyDefaults=1
            """);
        AppDataPaths.ResetForTests();
        var replacement = Path.Combine(Path.GetTempPath(), $"pt-mut-repl-{Guid.NewGuid():N}");
        AppDataPaths.SetLogsFolder(replacement);

        var lines = File.ReadAllLines(AppDataPaths.InstallConfigFile);
        var keyLines = lines.Where(l => l.StartsWith("LogsFolder=", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Single(keyLines);
        Assert.Contains(replacement, keyLines[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(initial, string.Join('\n', lines), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteIniStopsAtNextSectionWhenSearchingForKey()
    {
        Directory.CreateDirectory(AppDataPaths.Config);
        File.WriteAllText(AppDataPaths.InstallConfigFile, """
            [Install]
            StartWithWindows=1
            [Other]
            LogsFolder=ignored
            """);
        AppDataPaths.ResetForTests();
        var custom = Path.Combine(Path.GetTempPath(), $"pt-mut-cross-{Guid.NewGuid():N}");
        AppDataPaths.SetLogsFolder(custom);

        var text = File.ReadAllText(AppDataPaths.InstallConfigFile);
        Assert.Contains($"LogsFolder={custom}", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[Other]", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LogsFolder=ignored", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadInstallDefaultsUsesOnlyInstallSectionAndTrimsPaths()
    {
        var raw = $"  {Path.Combine(Path.GetTempPath(), $"pt-mut-trim-{Guid.NewGuid():N}")}  ";
        WriteInstallIni($"""
            [Install]
            BackupsFolder={raw}
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();
        Assert.NotNull(defaults);
        Assert.Null(defaults.LogsFolder);
        Assert.Equal(Path.GetFullPath(raw.Trim()), defaults.BackupsFolder);
        Assert.Equal(Path.GetFullPath(raw.Trim()), AppDataPaths.Backups);
    }

    [Fact]
    public void MalformedIniLinesWithLeadingEqualsAreIgnored()
    {
        WriteInstallIni("""
            [Install]
            =onlyvalue
            StartWithWindows=0
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();
        Assert.NotNull(defaults);
        Assert.False(defaults.StartWithWindows);
    }

    private static void WriteInstallIni(string contents)
    {
        Directory.CreateDirectory(AppDataPaths.Config);
        File.WriteAllText(AppDataPaths.InstallConfigFile, contents);
    }
}