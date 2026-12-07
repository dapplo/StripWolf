using System.Net.NetworkInformation;

namespace StripWolf.Core.Services;

/// <summary>
/// Desktop (and iOS) implementation: the connection is never reported as metered, a returning connection is detected
/// with <see cref="NetworkChange"/>.
/// </summary>
public sealed class DefaultNetworkConnectionService : INetworkConnectionService, IDisposable
{
    private readonly Lock _lock = new();
    private EventHandler? _networkRestored;
    private bool _isListening;
    private bool _wasAvailable;

    public bool IsConnectionMetered() => false;

    /// <summary>
    /// The system events are only subscribed while there are handlers
    /// </summary>
    public event EventHandler? NetworkRestored
    {
        add
        {
            lock (_lock)
            {
                _networkRestored += value;
                StartListening();
            }
        }
        remove
        {
            lock (_lock)
            {
                _networkRestored -= value;
                if (_networkRestored is null)
                {
                    StopListening();
                }
            }
        }
    }

    private void StartListening()
    {
        if (_isListening)
        {
            return;
        }

        try
        {
            _wasAvailable = NetworkInterface.GetIsNetworkAvailable();
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            _isListening = true;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
        {
            Logger.Warning($"Network changes can't be observed on this platform: {ex.Message}");
        }
    }

    private void StopListening()
    {
        if (!_isListening)
        {
            return;
        }

        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _isListening = false;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        OnNetworkChanged(e.IsAvailable, addressChanged: false);
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        bool isAvailable;
        try
        {
            isAvailable = NetworkInterface.GetIsNetworkAvailable();
        }
        catch (NetworkInformationException)
        {
            return;
        }

        OnNetworkChanged(isAvailable, addressChanged: true);
    }

    private void OnNetworkChanged(bool isAvailable, bool addressChanged)
    {
        EventHandler? handlers;
        lock (_lock)
        {
            var wasAvailable = _wasAvailable;
            _wasAvailable = isAvailable;
            // Virtual adapters (Hyper-V, Docker, VPN) keep Windows "available" when the Wi-Fi drops, then the returning
            // Wi-Fi only shows as an address change
            if (!isAvailable || wasAvailable && !addressChanged)
            {
                return;
            }

            handlers = _networkRestored;
        }

        handlers?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _networkRestored = null;
            StopListening();
        }
    }
}
