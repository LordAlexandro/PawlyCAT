namespace PawlyCAT.Core;

internal sealed class ClientNetworkBlockedException() : HttpRequestException("Network access is disabled by PawlyCAT.");

/// <summary>Process-wide desktop network policy. Local commands and IPC do not use it.</summary>
public static class ClientNetworkAccess
{
    private static readonly object Gate = new();
    private static CancellationTokenSource _onlineLifetime = new();
    private static CancellationTokenSource _accountLifetime = new();
    private static bool _offline;
    private static bool _updateRequired;

    public static bool IsOffline { get { lock (Gate) return _offline; } }
    public static bool IsAccountBlocked { get { lock (Gate) return _offline || _updateRequired; } }

    public static void SetOffline(bool value) => SetBlocked(ref _offline, ref _onlineLifetime, value);
    public static void SetUpdateRequired(bool value) => SetBlocked(ref _updateRequired, ref _accountLifetime, value);

    public static CancellationTokenSource BeginRequest(CancellationToken cancellationToken, bool account = false)
    {
        lock (Gate)
        {
            if (_offline || (account && _updateRequired))
                throw new ClientNetworkBlockedException();

            return account
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _onlineLifetime.Token, _accountLifetime.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _onlineLifetime.Token);
        }
    }

    private static void SetBlocked(ref bool blocked, ref CancellationTokenSource lifetime, bool value)
    {
        CancellationTokenSource previous;
        lock (Gate)
        {
            if (blocked == value) return;
            blocked = value;
            previous = lifetime;
            lifetime = new();
        }
        previous.Cancel();
        previous.Dispose();
    }
}
