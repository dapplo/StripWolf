using System;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Net;
using StripWolf.Core.Services;

namespace StripWolf.Core.Android.Services;

public class AndroidNetworkConnectionService : INetworkConnectionService
{
    private readonly Lock _lock = new();
    private EventHandler? _networkRestored;
    private DefaultNetworkCallback? _callback;

    private static ConnectivityManager? GetConnectivityManager()
    {
        return Application.Context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
    }

    public bool IsConnectionMetered()
    {
        var connectivityManager = GetConnectivityManager();
        if (connectivityManager is null)
        {
            return false;
        }

        return connectivityManager.IsActiveNetworkMetered;
    }

    /// <summary>
    /// Raised when the default network has internet again (validated by Android). The network callback is only
    /// registered while there are handlers.
    /// </summary>
    public event EventHandler? NetworkRestored
    {
        add
        {
            lock (_lock)
            {
                _networkRestored += value;
                if (_callback is null)
                {
                    RegisterCallback();
                }
            }
        }
        remove
        {
            lock (_lock)
            {
                _networkRestored -= value;
                if (_networkRestored is null && _callback is not null)
                {
                    try
                    {
                        GetConnectivityManager()?.UnregisterNetworkCallback(_callback);
                    }
                    catch (Java.Lang.IllegalArgumentException)
                    {
                        // Not registered
                    }
                    _callback = null;
                }
            }
        }
    }

    private void RegisterCallback()
    {
        var connectivityManager = GetConnectivityManager();
        if (connectivityManager is null)
        {
            return;
        }

        try
        {
            var callback = new DefaultNetworkCallback(this, GetValidatedNetwork(connectivityManager));
            connectivityManager.RegisterDefaultNetworkCallback(callback);
            _callback = callback;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Network changes can't be observed: {ex.Message}");
        }
    }

    private static Network? GetValidatedNetwork(ConnectivityManager connectivityManager)
    {
        var network = connectivityManager.ActiveNetwork;
        if (network is null)
        {
            return null;
        }

        var capabilities = connectivityManager.GetNetworkCapabilities(network);
        return capabilities?.HasCapability(NetCapability.Validated) == true ? network : null;
    }

    private void RaiseNetworkRestored()
    {
        EventHandler? handlers;
        lock (_lock)
        {
            handlers = _networkRestored;
        }

        handlers?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Follows the default network: a network which reaches the internet (validated) and isn't the one we already had
    /// means the connection came back, or the device switched networks (e.g. from mobile data to Wi-Fi).
    /// </summary>
    private sealed class DefaultNetworkCallback : ConnectivityManager.NetworkCallback
    {
        private readonly AndroidNetworkConnectionService _owner;
        private readonly Lock _stateLock = new();
        private Network? _validatedNetwork;

        public DefaultNetworkCallback(AndroidNetworkConnectionService owner, Network? validatedNetwork)
        {
            _owner = owner;
            _validatedNetwork = validatedNetwork;
        }

        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities)
        {
            base.OnCapabilitiesChanged(network, networkCapabilities);
            if (!networkCapabilities.HasCapability(NetCapability.Validated))
            {
                return;
            }

            lock (_stateLock)
            {
                if (network.Equals(_validatedNetwork))
                {
                    return;
                }
                _validatedNetwork = network;
            }

            _owner.RaiseNetworkRestored();
        }

        public override void OnLost(Network network)
        {
            base.OnLost(network);
            lock (_stateLock)
            {
                if (network.Equals(_validatedNetwork))
                {
                    _validatedNetwork = null;
                }
            }
        }
    }
}
