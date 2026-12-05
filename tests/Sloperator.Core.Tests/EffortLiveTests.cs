using System.Text.Json.Nodes;
using Sloperator.Core.Llm;
using Sloperator.Core.Settings;
using Xunit;

namespace Sloperator.Core.Tests;

/// <summary>
/// Opt-in checks of the effort a real server lists and receives. BB_LIVE_URL picks the server,
/// BB_LIVE_KEY its key and BB_LIVE_MODEL the model; an empty model checks the automatic pick too.
/// </summary>
public class EffortLiveTests
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("BB_LIVE_URL");
    private static readonly string Key = Environment.GetEnvironmentVariable("BB_LIVE_KEY") ?? "";
    private static readonly string Model = Environment.GetEnvironmentVariable("BB_LIVE_MODEL") ?? "";

    [Fact]
    public async Task The_probe_and_auto_and_manual_effort_requests_agree()
    {
        Assert.SkipWhen(Url is null, "Set BB_LIVE_URL to run.");
        var ct = TestContext.Current.CancellationToken;
        var recorder = new Recorder { InnerHandler = new HttpClientHandler() };
        using var http = new HttpClient(recorder) { Timeout = TimeSpan.FromMinutes(5) };
        var server = new ServerSettings { BaseUrl = Url!, ApiKey = Key, Model = Model, Effort = Efforts.Auto };

        var probe = await ServerProbe.CheckAsync(http, server, ct);
        Assert.True(probe.Reachable, probe.Message);
        Assert.NotNull(probe.Model);
        server.BaseUrl = probe.BaseUrl!;
        server.Model = probe.Model!;
        server.EffortLevels = probe.Efforts ?? [];
        if (server.BaseUrl.Contains("api.moonshot.ai", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Equal("kimi-k3.1-pro", probe.Model);
            Assert.Equal(["low", "high", "max"], server.EffortLevels);
        }
        TestContext.Current.SendDiagnosticMessage($"{server.BaseUrl} {server.Model}: efforts {(server.EffortLevels.Count > 0 ? string.Join(", ", server.EffortLevels) : "none")}; Auto sends {server.EffortInUse ?? "none"}");

        await Request("Auto");
        Assert.Equal(server.EffortInUse, EffortSent(recorder.Sent[^1].Body));

        if (server.EffortLevels.Contains("low"))
        {
            server.Effort = "low";
            await Request("manual Low");
            Assert.Equal("low", EffortSent(recorder.Sent[^1].Body));
        }

        async Task Request(string label)
        {
            recorder.Sent.Clear();
            var backend = BackendConnection.Create(http, server);
            backend.Options.MaxTokens = 1024;
            var reply = await backend.Client.CompleteAsync([ChatMessage.User("Reply with exactly OK.")], [], backend.Options, null, ct);
            Assert.False(string.IsNullOrWhiteSpace(reply.Content));
            Assert.Equal(200, recorder.Sent[^1].Status);
            TestContext.Current.SendDiagnosticMessage($"{label}: effort {EffortSent(recorder.Sent[^1].Body) ?? "none"}, HTTP {recorder.Sent[^1].Status}");
        }
    }

    private static string? EffortSent(JsonObject body) =>
        (string?)body["reasoning_effort"] ?? (string?)body["output_config"]?["effort"] ?? (string?)body["reasoning"]?["effort"];

    private sealed class Recorder : DelegatingHandler
    {
        public List<(JsonObject Body, int Status)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct)) as JsonObject;
            var response = await base.SendAsync(request, ct);
            if (body?["messages"] is not null)
                Sent.Add((body, (int)response.StatusCode));
            return response;
        }
    }
}
