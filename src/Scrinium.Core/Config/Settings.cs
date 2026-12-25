using System.Text.Json.Serialization;
using Scrinium.Ai;

namespace Scrinium.Core
{
    /// <summary>Extraction and highlight limits (0 = no limit); applied to Scrinium.Search.Extraction.ExtractionLimits.</summary>
    internal sealed class SearchSettings
    {
        public long TextMb { get; set; } = 500;
        public long XmlPartMb { get; set; } = 100;
        public long EpubChapterMb { get; set; } = 20;
        public long ZipEntryMb { get; set; } = 2048;
        public long ZipTotalMb { get; set; } = 10240;
        public long ZipCharsM { get; set; } = 50;
        public long HighlightCharsM { get; set; } = 2;
        public long PreviewCharsM { get; set; } = 2;

        /// <summary>Extra extensions read as plain text, separated by spaces or commas (needs a restart).</summary>
        public string ExtraTextExtensions { get; set; } = "";
    }

    /// <summary>A stored query shown under "Búsquedas" in the tree; selecting it runs the search again, so it is always current.</summary>
    internal sealed class SavedSearch
    {
        public string Name { get; set; } = "";
        public string Query { get; set; } = "";

        /// <summary>Base the search is limited to. Empty = every index.</summary>
        public string Base { get; set; } = "";

        /// <summary>Folder (inside the base) the search is limited to, with its subfolders. Empty = the whole base.</summary>
        public string Folder { get; set; } = "";

        /// <summary>Group of bases the search is limited to, by name (<see cref="Base"/> is empty then). Null = none; not written, so older files stay the same.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string Group { get; set; }
    }

    /// <summary>
    /// Colors and defaults of the PDF annotation tools (pdf.js). Edited in the shared configuration file; empty or 0 = pdf.js' own default.
    /// Colors are #RRGGBB.
    /// </summary>
    internal sealed class PdfAnnotationSettings
    {
        /// <summary>Highlight palette, name → color. Names that pdf.js knows (yellow, green, blue, pink, red) get a translated tooltip.</summary>
        public Dictionary<string, string> HighlightColors { get; set; } = new Dictionary<string, string>
        {
            ["yellow"] = "#FFFF98", ["green"] = "#53FFBC", ["blue"] = "#80EBFF", ["pink"] = "#FFCBE6", ["red"] = "#FF4F5F",
        };

        /// <summary>Highlight color selected when a PDF opens. Empty = the first of the palette.</summary>
        public string HighlightDefault { get; set; } = "";

        public string InkColor { get; set; } = "";

        /// <summary>Pen thickness in pdf.js units (1–20). 0 = pdf.js default.</summary>
        public int InkThickness { get; set; }

        public string TextColor { get; set; } = "";

        /// <summary>Font size of text notes. 0 = pdf.js default.</summary>
        public int TextSize { get; set; }

        /// <summary>Colour of the underline and strike-out marks (the app's own tools, written as real PDF annotations on saving).</summary>
        public string UnderlineColor { get; set; } = "#1E66D0";
        public string StrikeOutColor { get; set; } = "#D92B2B";
    }

    internal sealed class RulesSettings
    {
        /// <summary>Folder (inside a base) under which files are archived. Empty = no rule.</summary>
        public string ArchiveFolder { get; set; } = "";
        public string ArchiveSubfolder { get; set; } = "scraps";

        /// <summary>The automatic rules, tried in this order. The archive-by-date rule above is applied last, to what none of them handled.</summary>
        public List<AutoRule> Items { get; set; } = new List<AutoRule>();
    }

    internal sealed class AudioSettings
    {
        /// <summary>Folder the audios to process are taken from. Results go to the Inbox. Empty = audio is off.</summary>
        public string InputFolder { get; set; } = "";
        public bool CleanNoise { get; set; } = true;
        public bool Transcribe { get; set; } = true;

        /// <summary>Let Whisper use the graphics card (Vulkan, CoreML) when there is one.</summary>
        public bool UseWhisperGpu { get; set; } = true;
        public bool Summarize { get; set; } = true;

        /// <summary>Language code Whisper listens for.</summary>
        public string Language { get; set; } = "es";
        public string WhisperModelFile { get; set; } = "ggml-large-v3-turbo.bin";

        /// <summary>Extra folder with ffmpeg.exe, deep-filter.exe and models\. Empty = Anaquel's tools, then DeskPanel's, then PATH.</summary>
        public string ToolsFolder { get; set; } = "";

        /// <summary>Custom prompt for the audio summary; null while it equals the built-in one.</summary>
        public string SummaryPrompt { get; set; }

        /// <summary>
        /// Library folder of processed audios. When set (and noise cleaning is on) an audio without a leading number gets the next one found here
        /// before it is processed, and the cleaned m4a is also copied here. Empty = no numbering, no extra copy.
        /// </summary>
        public string ProcessedFolder { get; set; } = "";

        /// <summary>Copy the cleaned audio to the cache folder too (it is the big file).</summary>
        public bool CacheCleanAudio { get; set; } = true;

        /// <summary>Audio notes recorded with the microphone button: write their transcription (needs the Whisper model), and also a summary of it.</summary>
        public bool TranscribeNotes { get; set; } = true;
        public bool SummarizeNotes { get; set; }
    }

    /// <summary>Web interface settings of this computer. Never shared: they open a port, and the password hash lives in the secret store.</summary>
    internal sealed class WebSettings
    {
        public bool Enabled { get; set; }

        /// <summary>True = reachable from the local network; false = only from this computer.</summary>
        public bool Lan { get; set; }

        public int Port { get; set; } = 8787;
        public bool AllowDownloads { get; set; }

        /// <summary>Phones, the browser extension and the web page itself may send files and notes to the Inbox.</summary>
        public bool AllowUploads { get; set; }

        public int MaxUploadMB { get; set; } = 500;

        /// <summary>Serve over HTTPS with the certificate made in Configuración › Web (needed to install the page as an app, use the microphone and the Android share menu).</summary>
        public bool Https { get; set; }

        /// <summary>Names or addresses added to the certificate besides this computer's own (for instance its address inside the VPN).</summary>
        public string HttpsNames { get; set; } = "";

        /// <summary>Only these indexes (by name) can be searched from the web.</summary>
        public List<string> PublishedIndexes { get; set; } = new List<string>();

        /// <summary>The Inbox can be read and filed from the web with the password (moved into the bases, renamed, sent to the Recycle Bin). Off by default.</summary>
        public bool AllowInbox { get; set; }

        /// <summary>PDFs of the published indexes and of the Inbox can be annotated from the web (the viewer saves the annotated PDF over the original, keeping the previous version). Off by default.</summary>
        public bool AllowAnnotations { get; set; }

        /// <summary>For an app that keeps the web password's hash with these settings instead of in its secret store.</summary>
        public string PasswordHash { get; set; } = "";

        /// <summary>SHA-256 (hex) of the upload key for clients without a session; the key itself is shown once and never kept.</summary>
        public string UploadTokenHash { get; set; } = "";

        public WebSettings Copy() => new WebSettings
        {
            Enabled = Enabled, Lan = Lan, Port = Port, AllowDownloads = AllowDownloads, AllowUploads = AllowUploads, MaxUploadMB = MaxUploadMB,
            Https = Https, HttpsNames = HttpsNames, PublishedIndexes = PublishedIndexes?.ToList() ?? new List<string>(), AllowInbox = AllowInbox, AllowAnnotations = AllowAnnotations,
            PasswordHash = PasswordHash, UploadTokenHash = UploadTokenHash,
        };
    }

    /// <summary>The language model used to summarise and translate. API keys are NOT here: they go to the encrypted secret store.</summary>
    internal sealed class AiSettings
    {
        /// <summary>LmStudio, Gemini or Claude.</summary>
        public string Provider { get; set; } = "LmStudio";
        public string LmStudioUrl { get; set; } = "http://localhost:1234/v1";
        public string LmStudioModel { get; set; } = "";
        public string GeminiModel { get; set; } = "gemini-2.5-pro";
        public string ClaudeModel { get; set; } = "claude-sonnet-5-5";
        public double Temperature { get; set; } = 0.4;

        /// <summary>Language the summaries are written in.</summary>
        public string Language { get; set; } = "español";

        /// <summary>Model for each task ("summary", "translate", "ask") as "Provider|model"; a task not listed uses the default provider and model above.</summary>
        public Dictionary<string, string> TaskModels { get; set; } = new Dictionary<string, string>();

        /// <summary>Models the user added by hand ("Provider|model"), e.g. a cheap cloud model for summaries.</summary>
        public List<string> ExtraModels { get; set; } = new List<string>();

        /// <summary>The LM Studio models seen the last time the list was fetched, so the choices are there without the server being on.</summary>
        public List<string> LocalModels { get; set; } = new List<string>();

        /// <summary>When a task's model fails, ask before sending the request to the default one (which may be a paid cloud model).</summary>
        public bool AskBeforeFallback { get; set; } = true;

        /// <summary>LM Studio's own API (/api/v1/chat) instead of the OpenAI-compatible one: it applies the reasoning setting and says when an answer was cut.</summary>
        public bool LmStudioNativeApi { get; set; } = true;

        /// <summary>Sampling and reasoning per LM Studio model (edited by hand in config.json). Null = <see cref="Scrinium.Ai.LmStudioProfile.Defaults"/>, so improvements to those arrive by themselves.</summary>
        public List<Scrinium.Ai.LmStudioProfile> LmStudioProfiles { get; set; }

        public Scrinium.Ai.LmStudioOptions LmStudioOptions(string task) => new Scrinium.Ai.LmStudioOptions
        {
            NativeApi = LmStudioNativeApi,
            Profiles = LmStudioProfiles ?? Scrinium.Ai.LmStudioProfile.Defaults(),
            Task = task,
        };
    }
}
