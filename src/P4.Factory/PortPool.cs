using System.Net;
using System.Net.Sockets;

namespace AzureClub.P4.Factory;

/// <summary>Porty hosta dla runtime workerów (domyślnie 4321–4330): jeden port na workera, zwalniany po jego sprzątnięciu.</summary>
public sealed class PortPool
{
    private readonly int _first;
    private readonly int _last;
    private readonly Func<int, bool> _isFree;
    private readonly HashSet<int> _taken = [];
    private readonly object _lock = new();

    public PortPool(int first, int last, Func<int, bool>? isFree = null)
    {
        _first = first;
        _last = last;
        _isFree = isFree ?? IsFreeOnHost;
    }

    public int Acquire()
    {
        lock (_lock)
        {
            for (var port = _first; port <= _last; port++)
            {
                if (_taken.Contains(port) || !_isFree(port))
                    continue;
                _taken.Add(port);
                return port;
            }
        }
        throw new InvalidOperationException($"brak wolnego portu w zakresie {_first}-{_last}");
    }

    public void Release(int port)
    {
        lock (_lock)
            _taken.Remove(port);
    }

    private static bool IsFreeOnHost(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
