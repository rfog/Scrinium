using Scrinium.Core.Platform;

namespace Anaquel.Mac;

/// <summary>The platform services of the core for macOS: the app's log file, its data folder and the Keychain.</summary>
internal static class MacPlatform
{
    public static void Register(string dataDirectory)
    {
        PlatformServices.Log = new MacLog();
        PlatformServices.Paths = new MacPaths(dataDirectory);
        PlatformServices.Secrets = new MacSecrets(new MacKeychainSecretStore());
    }

    private sealed class MacLog : IAppLog
    {
        public void Info(string message) => MacAppLog.Info(message);
        public void Warn(string message, Exception? ex = null) => MacAppLog.Warn(ex is null ? message : message + " — " + ex.GetType().Name + ": " + ex.Message);
        public void Error(string message, Exception? ex = null) => MacAppLog.Error(ex is null ? message : message + "\n" + ex);
    }

    private sealed class MacPaths(string dataDirectory) : IAppPaths
    {
        public string DataDir { get; } = dataDirectory;
        public string TempDir => Path.GetTempPath();
    }

    private sealed class MacSecrets(MacKeychainSecretStore keychain) : ISecretStore
    {
        public bool Has(string name) => !string.IsNullOrEmpty(keychain.Get(name));
        public string Get(string name) => keychain.Get(name) ?? "";
        public void Set(string name, string value) => keychain.Set(name, value);
        public void Remove(string name) => keychain.Delete(name);
    }
}
