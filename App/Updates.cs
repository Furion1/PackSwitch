using System.Reflection;
using PackSwitch.Core;
using Velopack;
using Velopack.Sources;

namespace PackSwitch;

/// <summary>Finds and downloads new versions. An app that was not installed with the installer never updates itself.</summary>
public sealed class Updates
{
    const string Home = "https://github.com/Furion1/PackSwitch";

    readonly UpdateManager? _manager;
    readonly string[] _args;
    VelopackAsset? _ready;

    /// <param name="folder">Folder that holds the releases, for testing. Null for the public ones.</param>
    /// <param name="args">Arguments the app gets again after an update.</param>
    /// <param name="applied">An update was installed just before this start.</param>
    public Updates(string? folder, string[] args, bool applied)
    {
        _args = args;
        Applied = applied;
        try
        {
            var manager = folder is null ? new UpdateManager(new GithubSource(Home, null, false)) : new UpdateManager(folder);
            if (manager.IsInstalled) _manager = manager;
        }
        catch (Exception) { /* Not installed: nothing to update. */ }
    }

    public bool Applied { get; }

    /// <summary>Version that is downloaded and waits for a restart.</summary>
    public string? Ready => _ready?.Version.ToString();

    public static string Current { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>True once a new version is downloaded. Without internet or releases, simply false.</summary>
    public async Task<bool> Fetch()
    {
        if (_manager is null) return false;
        try
        {
            if (await _manager.CheckForUpdatesAsync() is not { } found) return false;
            await _manager.DownloadUpdatesAsync(found);
            _ready = found.TargetFullRelease;
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Restart()
    {
        try { _manager!.ApplyUpdatesAndRestart(_ready, _args); }
        catch (Exception e) { throw new PackException(e.Message); }
    }
}
