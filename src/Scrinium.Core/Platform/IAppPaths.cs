namespace Scrinium.Core.Platform;

/// <summary>Where this computer keeps what the apps write: the data folder (config, logs, relations, positions, states) and a scratch folder.</summary>
public interface IAppPaths
{
    string DataDir { get; }
    string TempDir { get; }
}
