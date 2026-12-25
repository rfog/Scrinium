namespace Anaquel.Mac;

/// <summary>Keeps dispatcher failures visible and logged without terminating the user's session.</summary>
internal static class MacUiExceptionHandler
{
    internal static bool Handle(Exception exception, Action markHandled,
        Action<Exception> log, Action<Exception> present)
    {
        if (exception is OutOfMemoryException or StackOverflowException or AccessViolationException or
            System.Runtime.InteropServices.SEHException) return false;
        markHandled();
        try { log(exception); }
        catch { }
        try { present(exception); }
        catch { }
        return true;
    }
}
