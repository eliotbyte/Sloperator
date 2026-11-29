using Tmds.DBus.Protocol;

namespace Sloperator.Platform.Linux.Kde;

/// <summary>
/// The session bus, for the KDE and freedesktop services the backend calls. Calls are made
/// synchronously, as the platform interfaces are: each waits on the bus's own threads.
/// </summary>
internal static class SessionBus
{
    private static readonly Lazy<DBusConnection?> Shared = new(() =>
    {
        if (DBusAddress.Session is null)
            return null;
        try
        {
            var connection = new DBusConnection(DBusAddress.Session);
            connection.ConnectAsync().AsTask().GetAwaiter().GetResult();
            return connection;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException)
        {
            return null;
        }
    });

    /// <summary>The connection; null where there is no session bus.</summary>
    public static DBusConnection? Connection => Shared.Value;

    public static DBusConnection Require() => Connection ?? throw new InvalidOperationException("There is no D-Bus session bus.");

    /// <summary>Calls a method, its arguments written by <paramref name="write"/>, its reply read by <paramref name="read"/>.</summary>
    public static T Call<T>(string destination, string path, string iface, string member, string? signature, MessageWriterAction? write,
        Func<Message, T> read, int timeoutMs = 10_000)
    {
        var connection = Require();
        MessageBuffer message;
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination, path, iface, member, signature, MessageFlags.None);
            write?.Invoke(ref writer);
            message = writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
        var call = connection.CallMethodAsync(message, (m, _) => read(m), null);
        try
        {
            if (!call.Wait(timeoutMs))
                throw new TimeoutException($"{destination} didn't answer {member} in {timeoutMs / 1000} s.");
        }
        catch (AggregateException ex) when (ex.InnerException is { } inner)
        {
            // The D-Bus error itself (DBusErrorReplyException), not a wrapper around it.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(inner);
        }
        return call.Result;
    }

    public static void Call(string destination, string path, string iface, string member, string? signature = null, MessageWriterAction? write = null, int timeoutMs = 10_000) =>
        Call<object?>(destination, path, iface, member, signature, write, _ => null, timeoutMs);

    /// <summary>Writes a call's arguments; MessageWriter is a struct, so it is passed on by reference.</summary>
    public delegate void MessageWriterAction(ref MessageWriter writer);

    /// <summary>Whether a service has an owner on the bus now.</summary>
    public static bool HasOwner(string name)
    {
        if (Connection is null)
            return false;
        try
        {
            return Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s",
                (ref MessageWriter w) => w.WriteString(name), m => m.GetBodyReader().ReadBool(), 3000);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException)
        {
            return false;
        }
    }
}
