namespace Scrinium.Core.Platform;

/// <summary>Sends a file or folder to the system's trash instead of deleting it.</summary>
public interface IRecycleBin
{
    /// <summary>Returns false (and does nothing) when the item cannot be recovered from the trash on this system.</summary>
    bool Send(string path);
}
