using System;
using System.IO;
using Scrinium.Core.Platform;

namespace Anaquel
{
    /// <summary>The platform services of the core, for Windows: the file log of the app and its data folder.</summary>
    internal sealed class WindowsAppLog : IAppLog
    {
        public void Info(string message) => AppLog.Info(message);
        public void Warn(string message, Exception ex = null) => AppLog.Warn(message, ex);
        public void Error(string message, Exception ex = null) => AppLog.Error(message, ex);
    }

    internal sealed class WindowsAppPaths : IAppPaths
    {
        public string DataDir => Config.Dir;
        public string TempDir => Path.GetTempPath();
    }
}
