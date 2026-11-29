using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tmds.DBus.Protocol;

namespace Sloperator.Platform.Linux.Kde;

/// <summary>
/// KWin scripts run for an answer: under Wayland only the compositor knows the windows, where they
/// are and where the pointer is, and its scripting API is how a program asks. A script is written
/// to a file, loaded and run through KWin's D-Bus interface, and calls back an object Sloperator
/// puts on the bus (<c>callDBus</c>) with what it found, as JSON.
/// </summary>
internal sealed class KWinScripts : IPathMethodHandler
{
    private const string ObjectPath = "/dev/sloperator/KWinReply";
    private const string Interface = "dev.sloperator.KWinReply";

    public static readonly Lazy<KWinScripts?> Shared = new(() =>
    {
        if (SessionBus.Connection is not { } bus || !SessionBus.HasOwner("org.kde.KWin"))
            return null;
        var scripts = new KWinScripts(bus);
        bus.AddMethodHandler(scripts);
        return scripts;
    });

    private readonly DBusConnection _bus;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _waiting = new();
    private int _next;

    private KWinScripts(DBusConnection bus) => _bus = bus;

    string IPathMethodHandler.Path => ObjectPath;

    bool IPathMethodHandler.HandlesChildPaths => false;

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        if (request.InterfaceAsString == Interface && request.MemberAsString == "Reply")
        {
            var reader = request.GetBodyReader();
            var token = reader.ReadString();
            var json = reader.ReadString();
            if (_waiting.TryRemove(token, out var waiting))
                waiting.TrySetResult(json);
            if (!context.NoReplyExpected)
            {
                using var writer = context.CreateReplyWriter(null);
                context.Reply(writer.CreateMessage());
            }
        }
        else if (!context.NoReplyExpected)
        {
            context.ReplyUnknownMethodError();
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Runs <paramref name="body"/>, JavaScript for KWin in which <c>reply(value)</c> sends a value
    /// back, and returns that value; throws when KWin doesn't answer in time.
    /// </summary>
    public JsonNode? Run(string body, int timeoutMs = 3000)
    {
        var token = $"s{Interlocked.Increment(ref _next)}_{Environment.ProcessId}";
        var plugin = "sloperator_" + token;
        var file = Path.Combine(Path.GetTempPath(), plugin + ".js");
        var script =
            "function reply(value) { callDBus(" + Js(_bus.UniqueName!) + ", " + Js(ObjectPath) + ", " + Js(Interface) + ", \"Reply\", " +
            Js(token) + ", JSON.stringify(value === undefined ? null : value)); }\n" +
            "try {\n" + body + "\n} catch (e) { reply({ error: String(e) }); }\n";
        File.WriteAllText(file, script);
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[token] = answer;
        try
        {
            var id = SessionBus.Call("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss",
                (ref MessageWriter w) => { w.WriteString(file); w.WriteString(plugin); }, m => m.GetBodyReader().ReadInt32());
            if (id < 0)
                throw new InvalidOperationException("KWin didn't load Sloperator's script.");
            SessionBus.Call("org.kde.KWin", "/Scripting/Script" + id, "org.kde.kwin.Script", "run");
            if (!answer.Task.Wait(timeoutMs))
                throw new TimeoutException("KWin's script didn't answer.");
            var node = JsonNode.Parse(answer.Task.Result);
            if (node is JsonObject o && o["error"] is JsonValue error && o.Count == 1)
                throw new InvalidOperationException("KWin's script failed: " + error);
            return node;
        }
        finally
        {
            _waiting.TryRemove(token, out _);
            try
            {
                SessionBus.Call("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s",
                    (ref MessageWriter w) => w.WriteString(plugin), m => m.GetBodyReader().ReadBool(), 3000);
            }
            catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) { }
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    private static string Js(string s) => JsonSerializer.Serialize(s, Json.Default.String);
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class Json : System.Text.Json.Serialization.JsonSerializerContext;
