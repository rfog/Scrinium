using Avalonia.Input;

namespace Anaquel.Mac;

internal static class FeedPreviewKeyBridge
{
    internal const string InstallScript = """
        (() => {
          if (window.__anaquelFeedKeysInstalled) return true;
          window.__anaquelFeedKeysInstalled = true;
          document.addEventListener('keydown', event => {
            if (event.isComposing || event.ctrlKey || event.altKey || event.metaKey) return;
            const target = event.target;
            if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) return;
            const key = event.key === ' ' ? 'space' : event.key.length === 1 ? event.key.toLowerCase() : '';
            let command = null;
            if (key === 'g') command = event.shiftKey ? 'G' : 'g';
            else if (key === 'a') command = event.shiftKey ? 'A' : null;
            else if ('jkwfpmostr'.includes(key)) command = key;
            else if (key === 'space') command = key;
            if (!command) return;
            event.preventDefault();
            invokeCSharpAction('feedkey:' + command);
          }, true);
          return true;
        })()
        """;

    internal static bool TryResolveMessage(string? message, out Key key, out bool shifted)
    {
        shifted = false;
        key = message switch
        {
            "feedkey:j" => Key.J,
            "feedkey:k" => Key.K,
            "feedkey:g" => Key.G,
            "feedkey:G" => Shifted(Key.G, out shifted),
            "feedkey:space" => Key.Space,
            "feedkey:w" => Key.W,
            "feedkey:f" => Key.F,
            "feedkey:p" => Key.P,
            "feedkey:m" => Key.M,
            "feedkey:A" => Shifted(Key.A, out shifted),
            "feedkey:o" => Key.O,
            "feedkey:s" => Key.S,
            "feedkey:t" => Key.T,
            "feedkey:r" => Key.R,
            _ => Key.None,
        };
        return key != Key.None;
    }

    private static Key Shifted(Key key, out bool shifted)
    {
        shifted = true;
        return key;
    }
}
