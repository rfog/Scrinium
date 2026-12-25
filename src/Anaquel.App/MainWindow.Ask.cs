using System;
using System.Collections.Generic;

namespace Anaquel
{
    /// <summary>Ask the documents: the model answers from passages found in the indexes.</summary>
    public partial class MainWindow
    {
        AskWindow _ask;

        /// <summary>The rail button "ask the selection": the window opens (or comes forward) with the selected files as the only place to look.</summary>
        void OpenAskSelection()
        {
            var files = SelectedFiles();
            if (files.Count == 0) return; // SelectedFiles says so in the status bar
            AskFiles(files);
        }

        void AskFiles(List<string> files)
        {
            OpenAsk();
            _ask.UseSelection(files);
        }

        void OpenAsk()
        {
            if (_ask != null) { _ask.Activate(); return; }
            _ask = new AskWindow(_config, _secrets, _index, note => _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(note, note) }, false),
                () => new AskWindow.Place(_root, _current, SearchScope, CurrentGroup?.Name)) { Owner = this };
            _ask.Closed += (_, __) => _ask = null;
            _ask.Show();
        }
    }
}