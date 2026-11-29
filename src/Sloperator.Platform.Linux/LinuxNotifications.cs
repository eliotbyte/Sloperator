using System.Collections.Concurrent;
using Sloperator.Core.Platform;
using Sloperator.Platform.Linux.Kde;
using Tmds.DBus.Protocol;

namespace Sloperator.Platform.Linux;

/// <summary>
/// The desktop's notifications (org.freedesktop.Notifications, which KDE, GNOME and the others
/// serve): one shown per tag, which a later one with the same tag takes the place of; a click on it
/// (its default action) calls back.
/// </summary>
internal sealed class LinuxNotifications : INotifications
{
    private const string Service = "org.freedesktop.Notifications", ObjectPath = "/org/freedesktop/Notifications", Interface = "org.freedesktop.Notifications";

    private readonly ConcurrentDictionary<string, uint> _shown = new();
    private readonly ConcurrentDictionary<uint, Action> _clicks = new();
    private int _watching;

    public bool Show(string tag, string title, string text, string? iconFile, Action clicked)
    {
        if (SessionBus.Connection is not { } bus)
            return false;
        try
        {
            Watch(bus);
            var replaces = _shown.GetValueOrDefault(tag);
            var id = SessionBus.Call(Service, ObjectPath, Interface, "Notify", "susssasa{sv}i", (ref MessageWriter w) =>
            {
                w.WriteString("Sloperator");
                w.WriteUInt32(replaces);
                w.WriteString(iconFile is { Length: > 0 } ? "file://" + iconFile : "");
                w.WriteString(title);
                w.WriteString(text);
                w.WriteArray(new[] { "default", "Open" });
                var hints = w.WriteDictionaryStart();
                w.WriteDictionaryEnd(hints);
                w.WriteInt32(-1);
            }, m => m.GetBodyReader().ReadUInt32(), 5000);
            if (replaces != 0)
                _clicks.TryRemove(replaces, out _);
            _shown[tag] = id;
            _clicks[id] = clicked;
            return true;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Listens for clicks on Sloperator's notifications, once.</summary>
    private void Watch(DBusConnection bus)
    {
        if (Interlocked.Exchange(ref _watching, 1) != 0)
            return;
        var rule = new MatchRule { Type = MessageType.Signal, Interface = Interface, Member = "ActionInvoked", Path = ObjectPath };
        _ = bus.AddMatchAsync(rule, (m, _) =>
        {
            var reader = m.GetBodyReader();
            return (Id: reader.ReadUInt32(), Action: reader.ReadString());
        }, (Notification<(uint Id, string Action)> n) =>
        {
            if (n.HasValue && n.Value.Action == "default" && _clicks.TryRemove(n.Value.Id, out var click))
                click();
        }, emitOnCapturedContext: false, ObserverFlags.None, null).AsTask();
    }

    public void Hide(string tag)
    {
        if (!_shown.TryRemove(tag, out var id))
            return;
        _clicks.TryRemove(id, out _);
        try { SessionBus.Call(Service, ObjectPath, Interface, "CloseNotification", "u", (ref MessageWriter w) => w.WriteUInt32(id), 3000); }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException) { }
    }

    /// <summary>Nothing to take away: the notification service keeps nothing of Sloperator's once they are closed.</summary>
    public void Forget()
    {
        foreach (var tag in _shown.Keys.ToList())
            Hide(tag);
    }
}
