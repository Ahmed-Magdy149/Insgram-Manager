namespace Insgram_Manager.Interfaces.Authentication;

/// <summary>
/// Thrown when the Instagram browser is already being used by another operation.
/// </summary>
public sealed class BrowserBusyException()
    : InvalidOperationException("The Instagram browser is busy. Pause the running job or wait for it to finish.");
