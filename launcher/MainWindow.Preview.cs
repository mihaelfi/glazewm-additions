using System.Windows.Media;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: the preview beside it (<see cref="PreviewWindow"/>): the selected window, the selected
/// clipboard entry's content, or a picture of the selected item (a background tab's screenshot).</summary>
public partial class MainWindow
{
    private static readonly PreviewSettings DefaultPreview = new();
    private PreviewWindow? _preview;
    private DispatcherTimer? _previewTimer;

    private PreviewSettings PreviewOptions => _settings?.Current.Preview ?? DefaultPreview;

    /// <summary>The words to highlight in a clipboard preview: the query as the search reads it (lower case, without
    /// <c>*</c> or <c>@N</c>); null while the action list is open or browsing (the box holds other text then), so the
    /// highlights stay as they were.</summary>
    private SearchTerms? PreviewTerms
    {
        get
        {
            if (InActionMode || Browsing) return null;
            var query = CurrentQuery;
            return new SearchTerms(query.Text.ToLowerInvariant(), query.Loose);
        }
    }

    private PreviewWindow CreatePreview()
    {
        var preview = new PreviewWindow(this);
        preview.SelectionChanged += UpdateFooter;
        preview.ImageClicked += target => OpenImageView(target);
        return preview;
    }

    /// <summary>The text selected in the clipboard preview of entry <paramref name="entryId"/>, or null.</summary>
    internal string? PreviewSelection(long entryId) => _preview?.SelectedText(entryId);

    /// <summary>Follows the selection (after <see cref="PreviewTiming"/>'s delay); the launcher's size is followed from
    /// <c>WM_SIZE</c> (<see cref="FrameHook"/>).</summary>
    private void SetUpPreview()
    {
        Results.SelectionChanged += (_, _) => QueuePreview();
    }

    /// <summary>The selected row's window, or its content (a clipboard entry, with <c>preview.clipboard</c> on); with the
    /// action list open, the row whose actions it shows.</summary>
    private IPreviewSubject? WantedPreview()
    {
        if (PrivateView || !IsVisible || _hiding || Browsing || !PreviewOptions.Enabled) return null;
        var item = InActionMode ? _actionItem : Results.SelectedItem as ResultItem;
        if (item?.Preview is { } window) return window;
        return PreviewOptions.Clipboard ? item?.ContentPreview : null;
    }

    /// <summary>The selection changed: show, swap or hide the preview once it has settled. The same clipboard entry kept
    /// (the query changed): its search words are highlighted again at once.</summary>
    private void QueuePreview()
    {
        var wanted = WantedPreview();
        if (wanted is ClipboardPreviewTarget && _preview is { } shown && Equals(shown.Shown, wanted) && PreviewTerms is { } terms)
            shown.Highlight(terms);
        var delay = PreviewTiming.DelayFor(_preview?.Shown, wanted);
        _previewTimer?.Stop();
        if (delay is null) return;
        if (_previewTimer is null)
        {
            _previewTimer = new DispatcherTimer(DispatcherPriority.Input);
            _previewTimer.Tick += (_, _) =>
            {
                _previewTimer.Stop();
                ApplyPreview();
            };
        }
        _previewTimer.Interval = delay.Value;
        _previewTimer.Start();
    }

    private void ApplyPreview()
    {
        var wanted = WantedPreview();
        if ((wanted as PreviewTarget)?.Picture?.Key != _pictureKey) CancelPicture();
        if (wanted is null) { _preview?.HidePreview(); return; }
        _preview ??= CreatePreview();
        if (wanted is ClipboardPreviewTarget content)
        {
            if (!Equals(_preview.Shown, content)) _ = ShowContentAsync(content);
            return;
        }
        if (wanted is not PreviewTarget window) return;
        if (Equals(_preview.Shown, window) && (window.Picture is null || _preview.PictureShown)) return;
        try
        {
            if (window.Picture is { } picture && _pictures.TryGetValue(picture.Key, out var known))
            {
                ShowPicture(window, known.Image, known.CapturedAt);
                return;
            }
            // The window (the tab in front) while the item's own picture is asked for, or for good when there's none.
            if (!Equals(_preview.Shown, window))
            {
                if (window.Handle != 0) _preview.ShowFor(window, _hwnd, PreviewOptions);
                else _preview.HidePreview();
            }
            if (window.Picture is { } wantedPicture && _pictureKey != wantedPicture.Key) FetchPicture(window, wantedPicture);
        }
        catch (Exception e)
        {
            Log.Error("preview", e);
            _preview.HidePreview();
        }
    }

    /// <summary>Loads a clipboard entry's preview off the UI thread (the database, the image file), then shows it if the
    /// row is still the one wanted.</summary>
    private async Task ShowContentAsync(ClipboardPreviewTarget target)
    {
        ClipboardPreviewContent? content;
        try { content = await Task.Run(target.Load); }
        catch (Exception e)
        {
            Log.Error("preview: loading a clipboard entry", e);
            content = null;
        }
        if (_preview is null || !Equals(WantedPreview(), target) || Equals(_preview.Shown, target)) return;
        if (content is null) { _preview.HidePreview(); return; }
        try { _preview.ShowContent(target, content, _hwnd, PreviewOptions, PreviewTerms ?? SearchTerms.Empty); }
        catch (Exception e)
        {
            Log.Error("preview", e);
            _preview.HidePreview();
        }
    }

    // ---- plugin pictures (a background tab's screenshot) ----

    private const int PictureCacheSize = 24;
    /// <summary>Pictures shown since the launcher opened, by <see cref="PreviewPicture.Key"/>; dropped when it hides.</summary>
    private readonly Dictionary<string, (ImageSource Image, long CapturedAt)> _pictures = new(StringComparer.Ordinal);
    private readonly Queue<string> _pictureOrder = new();
    private CancellationTokenSource? _pictureFetch;
    /// <summary>The picture asked for (or already answered) for the selected row.</summary>
    private string? _pictureKey;

    private async void FetchPicture(PreviewTarget target, PreviewPicture picture)
    {
        var cancel = _pictureFetch = new CancellationTokenSource();
        _pictureKey = picture.Key;
        PreviewImage? image = null;
        ImageSource? bitmap = null;
        try
        {
            image = await Task.Run(() => picture.Fetch(cancel.Token));
            if (image is not null) bitmap = await Task.Run(() => PreviewWindow.DecodePicture(image.Bytes));
        }
        catch (Exception e) { Log.Error("preview picture", e); }
        if (cancel.IsCancellationRequested || image is null || bitmap is null) return;
        _pictures[picture.Key] = (bitmap, image.CapturedAt);
        _pictureOrder.Enqueue(picture.Key);
        while (_pictureOrder.Count > PictureCacheSize) _pictures.Remove(_pictureOrder.Dequeue());
        if (Equals(WantedPreview(), target)) ShowPicture(target, bitmap, image.CapturedAt);
    }

    private void ShowPicture(PreviewTarget target, ImageSource image, long capturedAt)
    {
        if (_preview is null || target.Picture is not { } picture) return;
        var detail = $"{picture.Source} · {PreviewPicture.Age(capturedAt, DateTimeOffset.Now)}";
        if (!_preview.ShowPicture(target, image, detail, _hwnd, PreviewOptions)) _preview.HidePreview();
    }

    private void CancelPicture()
    {
        _pictureFetch?.Cancel();
        _pictureFetch = null;
        _pictureKey = null;
    }

    /// <summary>The launcher moved or changed height: the shown preview follows, or hides when it no longer fits.</summary>
    private void PlacePreview()
    {
        if (_preview?.Shown is null) return;
        if (!_preview.Place(_hwnd, PreviewOptions)) _preview.HidePreview();
    }

    private void HidePreview()
    {
        _previewTimer?.Stop();
        CancelPicture();
        _pictures.Clear();
        _pictureOrder.Clear();
        _preview?.HidePreview();
    }
}
