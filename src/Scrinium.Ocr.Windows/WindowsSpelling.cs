using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Scrinium.Ocr
{
    /// <summary>The spelling checker of Windows, which has the dictionaries of the languages that are installed.</summary>
    internal sealed class WindowsSpelling : ISpelling
    {
        // Making one takes longer than looking up a page of words. Null = there is none
        readonly ConcurrentDictionary<string, ISpellChecker> _checkers = new ConcurrentDictionary<string, ISpellChecker>();

        public IReadOnlyCollection<string> Unknown(string language, IReadOnlyCollection<string> words)
        {
            var checker = For(language);
            if (checker == null) return null;
            const int AtOnce = 2000;
            var unknown = new HashSet<string>();
            foreach (var some in words.Chunk(AtOnce))
            {
                // Two line breaks: it takes a word repeated after itself for a mistake
                var starts = new Dictionary<int, string>();
                var text = new System.Text.StringBuilder();
                foreach (var word in some) { starts[text.Length] = word; text.Append(word).Append("\r\n\r\n"); }
                var errors = checker.Check(text.ToString());
                while (errors.Next(out var error) == 0)
                {
                    if (starts.TryGetValue((int)error.StartIndex(), out var word)) unknown.Add(word);
                    Marshal.ReleaseComObject(error);
                }
                Marshal.ReleaseComObject(errors);
            }
            return unknown;
        }

        public IReadOnlyList<string> Suggest(string language, string word)
        {
            var checker = For(language);
            if (checker == null) return Array.Empty<string>();
            var found = new List<string>();
            var one = new string[1];
            var suggestions = checker.Suggest(word);
            while (suggestions.Next(1, one, IntPtr.Zero) == 0) found.Add(one[0]);
            Marshal.ReleaseComObject(suggestions);
            return found;
        }

        ISpellChecker For(string language) => _checkers.GetOrAdd(language, Make);

        static ISpellChecker Make(string language)
        {
            ISpellCheckerFactory factory = null;
            try
            {
                factory = (ISpellCheckerFactory)(object)new SpellCheckerFactory();
                var tag = Tag(factory, language);
                return tag == null ? null : factory.CreateSpellChecker(tag);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException) { OcrLog.Warn("No hay corrector de Windows para «" + language + "»", ex); return null; }
            finally { if (factory != null) Marshal.ReleaseComObject(factory); }
        }

        /// <summary>«es» can be es-ES or that of any other country.</summary>
        static string Tag(ISpellCheckerFactory factory, string language)
        {
            var all = new List<string>();
            var one = new string[1];
            var tags = factory.SupportedLanguages();
            while (tags.Next(1, one, IntPtr.Zero) == 0) all.Add(one[0]);
            var own = all.Where(t => t == language || t.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)).ToList();
            return new[] { language + "-" + language, "en-US" }.FirstOrDefault(t => own.Contains(t, StringComparer.OrdinalIgnoreCase)) ?? own.FirstOrDefault();
        }

        [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
        sealed class SpellCheckerFactory { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
        interface ISpellCheckerFactory
        {
            IEnumString SupportedLanguages();
            [return: MarshalAs(UnmanagedType.Bool)] bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string tag);
            ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string tag);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
        interface ISpellChecker
        {
            [return: MarshalAs(UnmanagedType.LPWStr)] string LanguageTag();
            IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
            IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
        interface IEnumSpellingError
        {
            /// <returns>1 = there are no more.</returns>
            [PreserveSig] int Next(out ISpellingError error);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
        interface ISpellingError { uint StartIndex(); }
    }
}
