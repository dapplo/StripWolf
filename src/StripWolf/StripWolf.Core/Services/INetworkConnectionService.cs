namespace StripWolf.Core.Services;

public interface INetworkConnectionService
{
    bool IsConnectionMetered();

    /// <summary>
    /// Raised when a network connection became available again (after none was available, or another network was
    /// joined). It can be raised several times in a row and on any thread: handlers should wait a moment before acting.
    /// </summary>
    event EventHandler? NetworkRestored;
}
