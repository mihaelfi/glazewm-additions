using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: the preview of the selected window beside it (<see cref="PreviewWindow"/>).</summary>
public partial class MainWindow
{
    private static readonly PreviewSettings DefaultPreview = new();
    private PreviewWindow? _preview;
    private DispatcherTimer? _previewTimer;

    private PreviewSettings PreviewOptions => _settings?.Current.Preview ?? DefaultPreview;

    /// <summary>Follows the selection (after <see cref="PreviewTiming"/>'s delay); the launcher's size is followed from
    /// <c>WM_SIZE</c> (<see cref="FrameHook"/>).</summary>
    private void SetUpPreview()
    {
        Results.SelectionChanged += (_, _) => QueuePreview();
    }

    /// <summary>The selected row's window; with the action list open, the row whose actions it shows.</summary>
    private PreviewTarget? WantedPreview()
    {
        if (!IsVisible || _hiding || Browsing || !PreviewOptions.Enabled) return null;
        var item = InActionMode ? _actionItem : Results.SelectedItem as ResultItem;
        return item?.Preview;
    }

    /// <summary>The selection changed: show, swap or hide the preview once it has settled.</summary>
    private void QueuePreview()
    {
        var delay = PreviewTiming.DelayFor(_preview?.Shown, WantedPreview());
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
        if (wanted is null) { _preview?.HidePreview(); return; }
        if (_preview?.Shown == wanted) return;
        _preview ??= new PreviewWindow(this);
        try { _preview.ShowFor(wanted, _hwnd, PreviewOptions); }
        catch (Exception e)
        {
            Log.Error("preview", e);
            _preview.HidePreview();
        }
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
        _preview?.HidePreview();
    }
}
