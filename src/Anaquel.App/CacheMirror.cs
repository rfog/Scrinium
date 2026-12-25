namespace Anaquel
{
    /// <summary>The app's name for <see cref="Scrinium.Core.CacheCopy"/>, which the server shares: a second copy of what is produced, in the cache folder.</summary>
    internal static class CacheMirror
    {
        /// <inheritdoc cref="Scrinium.Core.CacheCopy.Copy"/>
        public static string Copy(string cacheFolder, string sourcePath, bool overwrite) => Scrinium.Core.CacheCopy.Copy(cacheFolder, sourcePath, overwrite);
    }
}
