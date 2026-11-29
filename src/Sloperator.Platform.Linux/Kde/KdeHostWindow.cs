using Sloperator.Core.Platform;
using Tmds.DBus.Protocol;

namespace Sloperator.Platform.Linux.Kde;

/// <summary>
/// Keeps Sloperator's windows out of the agent's way under KWin: one a click lands on is kept below
/// the others for that action, and the active window goes from it to the frontmost other one.
/// </summary>
internal sealed class KdeHostWindow(KdeScreen screen) : IHostWindow
{
    public IDisposable StepAside(params (int X, int Y)[] points)
    {
        var moved = screen.OwnWindows().Where(w => points.Any(p => w.Bounds.Contains(p.X, p.Y)))
            .Select(w => screen.IdOf(w.Handle)).OfType<string>().ToList();
        if (moved.Count == 0)
            return Restore.None;
        foreach (var id in moved)
            screen.Act(id, "w.keepBelow = true;");
        Thread.Sleep(60);
        return new Restore(screen, moved);
    }

    public void YieldFocus()
    {
        var desktop = screen.Query(fresh: true);
        if (desktop.Active is not { } active || desktop.Windows.FirstOrDefault(w => w.Id == active) is not { } window || window.Pid != Environment.ProcessId)
            return;
        if (desktop.Windows.FirstOrDefault(w => w.Pid != Environment.ProcessId && w.Title.Length > 0) is { } next)
        {
            screen.Act(next.Id, "workspace.activeWindow = w;");
            Thread.Sleep(60);
        }
    }

    private sealed class Restore(KdeScreen screen, List<string> ids) : IDisposable
    {
        public static readonly IDisposable None = new Restore(null!, []);

        public void Dispose()
        {
            if (ids.Count == 0)
                return;
            Thread.Sleep(150);
            foreach (var id in ids)
                screen.Act(id, "w.keepBelow = false; if (workspace.raiseWindow) workspace.raiseWindow(w);");
        }
    }
}

/// <summary>
/// The keyboard layouts of KDE Plasma (org.kde.keyboard), for typing under Wayland
/// (<see cref="Uinput.UinputInput"/>): their xkb names, which is active, and switching.
/// </summary>
internal sealed class KdeKeyboardLayouts : Uinput.IKeyboardLayouts
{
    private const string Service = "org.kde.keyboard", Path = "/Layouts", Interface = "org.kde.KeyboardLayouts";

    public static bool Available => SessionBus.HasOwner(Service);

    public IReadOnlyList<string> Layouts()
    {
        try
        {
            return SessionBus.Call(Service, Path, Interface, "getLayoutsList", null, null, m =>
            {
                // a(sss): short name, variant, long name.
                var reader = m.GetBodyReader();
                var names = new List<string>();
                var end = reader.ReadArrayStart(DBusType.Struct);
                while (reader.HasNext(end))
                {
                    reader.AlignStruct();
                    names.Add(reader.ReadString());
                    reader.ReadString();
                    reader.ReadString();
                }
                return names;
            }, 3000);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException)
        {
            return [];
        }
    }

    public int Current()
    {
        try { return (int)SessionBus.Call(Service, Path, Interface, "getLayout", null, null, m => m.GetBodyReader().ReadUInt32(), 3000); }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) { return -1; }
    }

    public void Switch(int index)
    {
        try
        {
            SessionBus.Call(Service, Path, Interface, "setLayout", "u", (ref MessageWriter w) => w.WriteUInt32((uint)index),
                m => m.GetBodyReader().ReadBool(), 3000);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) { }
    }
}
