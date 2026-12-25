using System;

namespace Scrinium.Core.Config
{
    /// <summary>
    /// The address of the server's feed reader, as the desktop apps open it in a window of their own. The reader lives only in the server (always on), so
    /// the apps show its page instead of copying it: on the computer that runs it and on any other of the local network or the VPN that trusts its certificate.
    /// </summary>
    public static class ReaderAddress
    {
        /// <summary>
        /// What the person typed as a full address of the reader: «mi-servidor:8787» becomes «https://mi-servidor:8787/lector», a bare server gets «/lector».
        /// Null when it is not a web address. Without a scheme it assumes https: the server's own certificate is how the reader is meant to be reached.
        /// </summary>
        public static string Normalize(string typed) => Normalize(typed, "/lector");

        /// <summary>CruciGramix (crosswords, word searches and acrostics) and rePub (the ePub reader): two web apps of the user's own server, each in a window like the reader's. Empty: the address is asked the first time.</summary>
        public const string CrucigramixDefault = "";
        public const string RepubDefault = "";

        /// <summary>The same for any web app shown in a window of its own: <paramref name="defaultPath"/> is where a bare server leads («/» for an app at the root).</summary>
        public static string Normalize(string typed, string defaultPath)
        {
            var text = (typed ?? "").Trim();
            if (text.Length == 0) return null;
            if (!text.Contains("://")) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0) return null;
            var builder = new UriBuilder(uri) { Fragment = "" };
            if (builder.Path.Length <= 1) builder.Path = defaultPath;
            return builder.Uri.AbsoluteUri;
        }

        /// <summary>
        /// Whether the window may go there: the reader's own server only (its login page and API included). Anything else, an article's original or a link
        /// inside one, opens in the system browser, where the person's own sessions and protections are.
        /// </summary>
        public static bool SameServer(string reader, Uri target)
        {
            if (target == null || !Uri.TryCreate(reader, UriKind.Absolute, out var home)) return false;
            if (target.Scheme == "about" || target.Scheme == "data" || target.Scheme == "blob") return true;
            return string.Equals(target.Scheme, home.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(target.Host, home.Host, StringComparison.OrdinalIgnoreCase) && target.Port == home.Port;
        }
    }
}
