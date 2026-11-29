using System.Net;

namespace Sloperator.Core.Tests;

/// <summary>An HttpListener started on a free port of 127.0.0.1, for the tests' stand-in servers.</summary>
internal static class TestListener
{
    /// <summary>
    /// A port asked of the system is free only until it is let go of, and Linux hands the same one out
    /// again at once: another test's server took it in between now and then ("Address already in use"),
    /// so another port is tried.
    /// </summary>
    public static (HttpListener Listener, Uri Url) Start()
    {
        for (var attempt = 1; ; attempt++)
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var url = new Uri($"http://127.0.0.1:{port}/");
            var listener = new HttpListener();
            listener.Prefixes.Add(url.ToString());
            try
            {
                listener.Start();
                return (listener, url);
            }
            catch (HttpListenerException) when (attempt < 20)
            {
                listener.Close();
            }
        }
    }
}
