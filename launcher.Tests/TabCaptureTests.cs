using System.Windows.Media.Imaging;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher.Tests;

/// <summary>Screenshots of browser tabs for background tabs' previews (<see cref="TabCaptures"/>), with a fake capturer
/// and clock; the encoder on synthetic pixels.</summary>
public sealed class TabCaptureTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly WmWindow _edge = TestData.Window("Microsoft Edge", "msedge", "11");
    private readonly WmWindow _other = TestData.Window("Microsoft Edge", "msedge", "12");
    private DateTimeOffset _now = new(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);
    private readonly FakeCapturer _capturer = new();
    private bool _enabled = true;

    public void Dispose() => _dir.Dispose();

    private sealed class FakeCapturer : IWindowCapturer
    {
        public readonly List<long> Calls = [];
        public int Size = 10;
        public byte[]? Capture(long handle, int maxWidth)
        {
            Calls.Add(handle);
            return new byte[Size];
        }
    }

    private TabCaptures Captures() => new(_capturer, () => _enabled) { Clock = () => _now, Run = work => work() };

    private BrowserTab Tab(WmWindow host, string id, string title, bool active = false, bool isPrivate = false) =>
        new(host, 1, id, title, active, Profile: isPrivate ? new WindowProfile(null, null, true) : null);

    [Fact]
    public void Each_windows_front_tab_is_captured_and_shown_for_it_once_it_is_in_the_background()
    {
        var captures = Captures();
        var docs = Tab(_edge, "1", "Docs", active: true);
        captures.AfterRead([docs, Tab(_edge, "2", "Mail"), Tab(_other, "3", "Plan", active: true)]);
        Assert.Equal([_edge.Handle, _other.Handle], _capturer.Calls);

        // Docs is now a background tab: its own picture, with the browser and age in the caption.
        var background = docs with { IsActive = false };
        var picture = captures.PictureFor(background, "Edge");
        Assert.NotNull(picture);
        Assert.Equal(("Docs", "Edge"), (picture!.Title, picture.Source));
        var image = picture.Fetch(default).Result;
        Assert.Equal((10, _now.ToUnixTimeMilliseconds()), (image!.Bytes.Length, image.CapturedAt));

        // In front, the live window is shown; a tab with no picture or a changed title gets none.
        Assert.Null(captures.PictureFor(docs, "Edge"));
        Assert.Null(captures.PictureFor(Tab(_edge, "2", "Mail"), "Edge"));
        Assert.Null(captures.PictureFor(background with { Title = "Docs - edited" }, "Edge"));
    }

    [Fact]
    public void Private_windows_are_never_captured()
    {
        var captures = Captures();
        captures.AfterRead([Tab(_edge, "1", "Secret", active: true, isPrivate: true)]);
        Assert.Empty(_capturer.Calls);
        Assert.Equal(0, captures.Size.Count);
    }

    [Fact]
    public void A_front_tab_is_not_captured_again_within_half_a_minute_and_pictures_expire_after_two_hours()
    {
        var captures = Captures();
        var docs = Tab(_edge, "1", "Docs", active: true);
        captures.AfterRead([docs]);
        _now += TimeSpan.FromSeconds(20);
        captures.AfterRead([docs]);
        Assert.Single(_capturer.Calls);
        _now += TimeSpan.FromSeconds(20);
        captures.AfterRead([docs]);
        Assert.Equal(2, _capturer.Calls.Count);

        _now += TimeSpan.FromHours(2) + TimeSpan.FromMinutes(1);
        Assert.Null(captures.PictureFor(docs with { IsActive = false }, "Edge"));
    }

    [Fact]
    public void Pictures_of_closed_tabs_and_windows_go_with_them()
    {
        var captures = Captures();
        captures.AfterRead([Tab(_edge, "1", "Docs", active: true), Tab(_other, "3", "Plan", active: true)]);
        Assert.Equal(2, captures.Size.Count);
        captures.AfterRead([Tab(_edge, "1", "Docs", active: true)]);
        Assert.Equal(1, captures.Size.Count);
    }

    [Fact]
    public void The_caps_drop_the_least_recently_used_first()
    {
        var captures = Captures();
        for (int i = 0; i < TabCaptures.MaxCount + 5; i++)
        {
            captures.Store(new TabCapture(_edge.Handle, $"t{i}", $"Tab {i}", new byte[10], _now.ToUnixTimeMilliseconds()));
            // Tab 0 keeps being looked at, so it stays.
            Assert.NotNull(captures.For(Tab(_edge, "t0", "Tab 0")));
        }
        Assert.Equal(TabCaptures.MaxCount, captures.Size.Count);
        Assert.NotNull(captures.For(Tab(_edge, "t0", "Tab 0")));
        Assert.Null(captures.For(Tab(_edge, "t1", "Tab 1")));

        var big = Captures();
        for (int i = 0; i < 12; i++) big.Store(new TabCapture(_edge.Handle, $"b{i}", "Big", new byte[1024 * 1024], _now.ToUnixTimeMilliseconds()));
        Assert.True(big.Size.Bytes <= TabCaptures.MaxBytes);
        Assert.Equal(8, big.Size.Count);
    }

    [Fact]
    public void Off_nothing_is_captured_or_shown_and_clear_forgets_everything()
    {
        var captures = Captures();
        var docs = Tab(_edge, "1", "Docs", active: true);
        captures.AfterRead([docs]);
        _enabled = false;
        Assert.Null(captures.PictureFor(docs with { IsActive = false }, "Edge"));
        captures.AfterRead([Tab(_other, "3", "Plan", active: true)]);
        Assert.Single(_capturer.Calls);
        captures.Clear();
        Assert.Equal(0, captures.Size.Count);
        Assert.False(TestData.Settings(_dir, """{ "preview": { "tabCaptures": false } }""").Current.Preview.TabCaptures);
        Assert.True(TestData.Settings(_dir, "{}").Current.Preview.TabCaptures);
    }

    [Fact]
    public void Leaving_a_browser_window_captures_its_front_tab()
    {
        var captures = Captures();
        captures.FocusLeft(_edge, _ => [Tab(_edge, "1", "Mail"), Tab(_edge, "2", "Docs", active: true)]);
        Assert.NotNull(captures.For(Tab(_edge, "2", "Docs")));
        captures.FocusLeft(_other, _ => [Tab(_other, "3", "Secret", active: true, isPrivate: true)]);
        Assert.Single(_capturer.Calls);
    }

    [Fact]
    public void A_background_tab_row_previews_its_picture_and_the_window_meanwhile()
    {
        var captures = Captures();
        var docs = Tab(_edge, "1", "Docs", active: true);
        captures.AfterRead([docs]);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(),
            new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity()), captures: captures)
        {
            Tabs = [docs with { IsActive = false }, Tab(_edge, "2", "Mail", active: true)],
        };
        var context = new SearchContext(Query.Parse("docs").ToLower(), TestData.Snapshot(_edge), new Dictionary<string, double>(),
            AliasBook.NoHits, SearchScope.All);

        var preview = Assert.Single(provider.Search(context)).Item.Preview!;
        Assert.Equal(_edge.Handle, preview.Handle);
        Assert.Equal(PreviewTargets.BackgroundTabNote, preview.Note);
        Assert.Equal("Docs", preview.Picture!.Title);
    }

    [Fact]
    public void The_encoder_crops_scales_and_blank_pictures_are_refused()
    {
        int width = 200, height = 100;
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(i % 251), 40, 90, 255);

        var jpeg = PrintWindowCapturer.Encode(pixels, width, height, new System.Windows.Int32Rect(10, 0, 180, 100), maxWidth: 90);
        var frame = BitmapDecoder.Create(new MemoryStream(jpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal((90, 50), (frame.PixelWidth, frame.PixelHeight));

        Assert.False(PrintWindowCapturer.IsBlank(pixels));
        Assert.True(PrintWindowCapturer.IsBlank(new byte[width * height * 4]));
    }
}
