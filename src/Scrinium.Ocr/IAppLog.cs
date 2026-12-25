namespace Scrinium.Core.Platform;

/// <summary>The application log. Messages must not carry secrets: API keys and the text of documents are never logged.</summary>
public interface IAppLog
{
    void Info(string message);
    void Warn(string message, Exception ex = null);
    void Error(string message, Exception ex = null);
}
