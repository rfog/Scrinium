using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private void OpenAudioWindow()
    {
        var window = new AudioWindow(_config.Audio, _dataDirectory, _inboxDirectory, () => CreateAiClientAsync("summary"), ConfigureAudioAsync,
            MirrorAudioGeneratedFile, MacWritableFolderPolicy.ValidateOutput, CanReadAudioSourceAsync);
        _audioWindows.Add(window);
        window.Closed += (_, _) => _audioWindows.Remove(window);
        window.Show(this);
    }

    private async Task<AudioSettings?> ConfigureAudioAsync()
    {
        var dialog = new AudioSettingsDialog(_config.Audio, _dataDirectory, _config.Bases.Select(definition => definition.BaseRoot).ToArray());
        var result = await dialog.ShowDialog<AudioSettings?>(this);
        if (result is null) return null;
        var outputError = MacWritableFolderPolicy.ValidateOutput(result.ProcessedFolder);
        if (outputError is not null) { _status.Text = outputError; return null; }
        var toolsError = MacWritableFolderPolicy.Validate(result.ToolsFolder, _config.Bases.Select(definition => definition.BaseRoot));
        if (toolsError is not null) { _status.Text = toolsError; return null; }
        _config.Audio = result;
        SaveConfig();
        return result;
    }
}
