using System.Text;
using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>Reading GlazeWM's replies: an odd tree, and replies after a request that timed out.</summary>
public class GlazeClientTests
{
    private static GlazeClient Answering(string json)
    {
        var data = JsonDocument.Parse(json).RootElement.Clone();
        return new GlazeClient { SendOverride = _ => Task.FromResult(data) };
    }

    [Fact]
    public async Task An_odd_node_is_skipped_and_missing_fields_get_defaults()
    {
        var glaze = Answering("""
            {"monitors":[
              {"x":0,"y":0,"width":1920,"height":1080,"children":[
                {"type":"workspace","id":"w11","name":"11","isDisplayed":true,"hasFocus":true,"children":[
                  {"type":"window","id":"a","handle":42,"title":"Good","processName":"app","state":{"type":"floating"}},
                  {"type":"window","title":"No id"},
                  {"type":"split","children":[{"type":"window","id":"b","handle":"not a number","title":"Odd handle"}]}]},
                {"type":"workspace","id":"w12","children":[{"type":"window","id":"c","title":"In a nameless workspace"}]},
                {"type":"workspace","id":"w13","name":"13"}]},
              {"x":1920,"y":0,"width":1920,"height":1080,"scaleFactor":1.5,"hasFocus":true}]}
            """);

        var snapshot = await glaze.RefreshAsync();

        Assert.Equal(2, snapshot.Monitors.Count); // monitors are always kept: their positions are GlazeWM's indexes
        Assert.Equal(1.0, snapshot.Monitors[0].Scale);
        Assert.False(snapshot.Monitors[0].HasFocus);
        Assert.Equal(["11", "13"], snapshot.Workspaces.Select(w => w.Name));
        Assert.Equal(["Good", "Odd handle"], snapshot.Windows.Select(w => w.Title));
        Assert.Equal(42, snapshot.Windows[0].Handle);
        Assert.Equal("floating", snapshot.Windows[0].State);
        Assert.Equal(0, snapshot.Windows[1].Handle);
        Assert.Equal("tiling", snapshot.Windows[1].State);
    }

    [Fact]
    public async Task A_reply_without_monitors_is_an_error_not_an_empty_desktop()
    {
        await Assert.ThrowsAsync<GlazeException>(() => Answering("""{"something":"else"}""").RefreshAsync());
    }

    private static byte[] Reply(string message, string data) =>
        Encoding.UTF8.GetBytes($$"""{"messageType":"client_response","clientMessage":"{{message}}","data":{{data}},"success":true}""");

    [Fact]
    public async Task A_reply_never_sent_doesnt_shift_later_replies_to_the_wrong_request()
    {
        var glaze = new GlazeClient();
        var first = glaze.Expect("query monitors");
        var second = glaze.Expect("query monitors");
        first.TrySetCanceled(); // the first request timed out: GlazeWM never answered it

        glaze.Dispatch(Reply("query monitors", "{\"n\":2}"));

        Assert.Equal(2, (await second.Task).GetProperty("n").GetInt32());
    }
}
