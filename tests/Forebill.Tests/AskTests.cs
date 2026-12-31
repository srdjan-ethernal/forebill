using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;

namespace Forebill.Tests;

public class AskTests
{
    sealed class Models(string? general, string? forebill) : HttpMessageHandler
    {
        public List<int> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken stop)
        {
            Asked.Add(q.RequestUri!.Port); string text = (q.RequestUri.Port == 8081 ? general : forebill) ?? throw new HttpRequestException("refused");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = text } }) }.ToJsonString()) });
        }
    }
    static async Task<(string Command, List<int> Asked)> Ask(string question, string? general, string? forebill) { var m = new Models(general, forebill); var (c, say) = await Estimation.Ask.Choose("p", "Region: x", question, new HttpClient(m)); return (c is null ? say! : string.Join(' ', c), m.Asked); }

    [Fact]
    public async Task The_general_model_sorts_and_the_forebill_model_handles_money()
    {
        Assert.Equal(("review p --area security", 1), await Ask("can someone get in", "{\"about\":\"security\"}", null) is var a ? (a.Command, a.Asked.Count) : default);
        Assert.Equal("review p --area all", (await Ask("look at it all", "{\"about\":\"everything\"}", null)).Command);
        Assert.Equal("regions p", (await Ask("is Ireland cheaper", "{\"about\":\"money\"}", "{\"command\":\"regions\"}")).Command);
        // A number goes straight to the Forebill model, and so does everything when there is no general model or its answer is broken.
        var n = await Ask("get under $900", "{\"about\":\"speed\"}", "{\"command\":\"fit\",\"budget\":900}"); Assert.Equal("fit p --budget 900", n.Command); Assert.Equal([8080], n.Asked);
        foreach (var q in new[] { "orders on db.m7g.large", "move it to Frankfurt", "double the workers" }) Assert.Equal([8080], (await Ask(q, "{\"about\":\"speed\"}", "{\"command\":\"regions\"}")).Asked);
        foreach (var q in new[] { "slow path to S3", "turn on HTTP2", "is EC2 locked down" }) Assert.Equal([8081], (await Ask(q, "{\"about\":\"speed\"}", null)).Asked);
        Assert.Equal("estimate p", (await Ask("what is it", null, "{\"command\":\"estimate\"}")).Command); Assert.Equal("estimate p", (await Ask("what is it", "nonsense", "{\"command\":\"estimate\"}")).Command);
        await Assert.ThrowsAsync<NoModelException>(() => Ask("what is it", "{\"about\":\"money\"}", null));
    }
}
