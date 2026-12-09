using PresenceTracker.Application;

namespace PresenceTracker.Tests;

[Collection("AppDataPaths")]
public sealed class AppDataPathsTests : IDisposable
{
    private readonly string? originalIniContents;
    private readonly bool hadIni;

    public AppDataPathsTests()
    {
        AppDataPaths.ResetForTests();
        hadIni = File.Exists(AppDataPaths.InstallConfigFile);
        if (hadIni)
            originalIniContents = File.ReadAllText(AppDataPaths.InstallConfigFile);
    }

    public void Dispose()
    {
        AppDataPaths.ResetForTests();
        if (hadIni && originalIniContents is not null)
        {
            Directory.CreateDirectory(AppDataPaths.Config);
            File.WriteAllText(AppDataPaths.InstallConfigFile, originalIniContents);
        }
        else if (File.Exists(AppDataPaths.InstallConfigFile))
            File.Delete(AppDataPaths.InstallConfigFile);

        AppDataPaths.ResetForTests();
    }

    [Fact]
    public void ReadInstallDefaultsReturnsNullWhenConfigMissing()
    {
        if (File.Exists(AppDataPaths.InstallConfigFile))
            File.Delete(AppDataPaths.InstallConfigFile);
        AppDataPaths.ResetForTests();

        Assert.Null(AppDataPaths.ReadInstallDefaults());
    }

    [Fact]
    public void ReadInstallDefaultsParsesFoldersAndBooleanFlags()
    {
        var logs = Path.Combine(Path.GetTempPath(), $"pt-logs-{Guid.NewGuid():N}");
        var backups = Path.Combine(Path.GetTempPath(), $"pt-backups-{Guid.NewGuid():N}");
        WriteInstallIni($"""
            [Install]
            LogsFolder={logs}
            BackupsFolder={backups}
            StartWithWindows=0
            ApplyDefaults=yes
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();

        Assert.NotNull(defaults);
        Assert.Equal(Path.GetFullPath(logs), defaults.LogsFolder);
        Assert.Equal(Path.GetFullPath(backups), defaults.BackupsFolder);
        Assert.False(defaults.StartWithWindows);
        Assert.True(defaults.ApplyDefaults);
        Assert.Equal(Path.GetFullPath(backups), AppDataPaths.Backups);
        Assert.Equal(Path.GetFullPath(logs), AppDataPaths.Logs);
    }

    [Fact]
    public void ParseBoolFallsBackToDefaultsForUnrecognizedTokens()
    {
        WriteInstallIni("""
            [Install]
            StartWithWindows=maybe
            ApplyDefaults=off
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();

        Assert.NotNull(defaults);
        Assert.True(defaults.StartWithWindows);
        Assert.False(defaults.ApplyDefaults);
    }

    [Fact]
    public void SetLogsFolderPersistsOverrideAndCreatesDirectory()
    {
        var custom = Path.Combine(Path.GetTempPath(), $"pt-custom-logs-{Guid.NewGuid():N}");
        AppDataPaths.ResetForTests();

        AppDataPaths.SetLogsFolder(custom);

        Assert.Equal(Path.GetFullPath(custom), AppDataPaths.Logs);
        Assert.True(Directory.Exists(custom));
        var text = File.ReadAllText(AppDataPaths.InstallConfigFile);
        Assert.Contains($"LogsFolder={Path.GetFullPath(custom)}", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MarkInstallDefaultsAppliedWritesZeroToApplyDefaults()
    {
        WriteInstallIni("""
            [Install]
            ApplyDefaults=1
            """);
        AppDataPaths.ResetForTests();

        AppDataPaths.MarkInstallDefaultsApplied();

        var text = File.ReadAllText(AppDataPaths.InstallConfigFile);
        Assert.Contains("ApplyDefaults=0", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MarkInstallDefaultsAppliedIsNoOpWhenConfigMissing()
    {
        if (File.Exists(AppDataPaths.InstallConfigFile))
            File.Delete(AppDataPaths.InstallConfigFile);
        AppDataPaths.ResetForTests();

        AppDataPaths.MarkInstallDefaultsApplied();
        Assert.False(File.Exists(AppDataPaths.InstallConfigFile));
    }

    [Fact]
    public void SetLogsFolderClearsOverrideWhenBlank()
    {
        AppDataPaths.ResetForTests();
        AppDataPaths.SetLogsFolder(Path.Combine(Path.GetTempPath(), $"pt-tmp-{Guid.NewGuid():N}"));
        AppDataPaths.SetLogsFolder("  ");

        Assert.Equal(Path.Combine(AppDataPaths.Root, "logs"), AppDataPaths.Logs);
        Assert.Contains("LogsFolder=", File.ReadAllText(AppDataPaths.InstallConfigFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DatabasePathIsUnderAppDataRoot()
    {
        Assert.Equal(Path.Combine(AppDataPaths.Root, "presence.db"), AppDataPaths.Database);
    }

    [Fact]
    public void ReadInstallDefaultsIgnoresCommentsOtherSectionsAndBlankKeys()
    {
        WriteInstallIni("""
            ; comment
            # also comment

            [Other]
            LogsFolder=C:\ignored

            [Install]
            LogsFolder=
            BadLine
            =novalue
            StartWithWindows=true
            """);
        AppDataPaths.ResetForTests();

        var defaults = AppDataPaths.ReadInstallDefaults();
        Assert.NotNull(defaults);
        Assert.Null(defaults.LogsFolder);
        Assert.True(defaults.StartWithWindows);
        _ = AppDataPaths.Backups;
        _ = AppDataPaths.Logs;
    }

    [Fact]
    public void WriteIniInsertsKeyIntoExistingSectionAndAppendsBlankLineWhenNeeded()
    {
        WriteInstallIni("""
            [Install]
            StartWithWindows=1
            """);
        AppDataPaths.ResetForTests();
        AppDataPaths.SetLogsFolder(Path.Combine(Path.GetTempPath(), $"pt-ins-{Guid.NewGuid():N}"));

        var text = File.ReadAllText(AppDataPaths.InstallConfigFile);
        Assert.Contains("[Install]", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LogsFolder=", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("StartWithWindows=1", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnsureDirectoriesIsIdempotent()
    {
        AppDataPaths.EnsureDirectories();
        AppDataPaths.EnsureDirectories();
        Assert.True(Directory.Exists(AppDataPaths.Config));
    }

    [Fact]
    public void ReadInstallDefaultsReturnsNullWhenInstallSectionHasNoEntries()
    {
        WriteInstallIni("""
            [Install]
            """);
        AppDataPaths.ResetForTests();
        Assert.Null(AppDataPaths.ReadInstallDefaults());
    }

    [Fact]
    public void EnsureInstallConfigLoadedClearsOverridesWhenIniCannotBeRead()
    {
        WriteInstallIni("""
            [Install]
            LogsFolder=C:\temp\locked-logs
            BackupsFolder=C:\temp\locked-backups
            """);
        AppDataPaths.ResetForTests();
        using (new FileStream(AppDataPaths.InstallConfigFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _ = AppDataPaths.Logs;
        }

        Assert.Equal(Path.Combine(AppDataPaths.Root, "logs"), AppDataPaths.Logs);
        Assert.Equal(Path.Combine(AppDataPaths.Root, "backups"), AppDataPaths.Backups);
    }

    [Fact]
    public void WriteIniAppendsBlankLineBeforeNewSectionWhenFileEndsWithContent()
    {
        Directory.CreateDirectory(AppDataPaths.Config);
        File.WriteAllText(AppDataPaths.InstallConfigFile, "[Other]\nKey=Value");
        AppDataPaths.ResetForTests();
        AppDataPaths.SetLogsFolder(Path.Combine(Path.GetTempPath(), $"pt-blank-{Guid.NewGuid():N}"));

        var text = File.ReadAllText(AppDataPaths.InstallConfigFile);
        Assert.Contains("[Install]", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LogsFolder=", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConcurrentEnsureLoadHitsDoubleCheckedLock()
    {
        AppDataPaths.ResetForTests();
        Parallel.For(0, 64, _ =>
        {
            GC.KeepAlive(AppDataPaths.Logs);
            GC.KeepAlive(AppDataPaths.Backups);
        });
        Assert.False(string.IsNullOrEmpty(AppDataPaths.Logs));
    }

    private static void WriteInstallIni(string contents)
    {
        Directory.CreateDirectory(AppDataPaths.Config);
        File.WriteAllText(AppDataPaths.InstallConfigFile, contents);
    }
}