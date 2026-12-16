using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: helpers the pipe drives (query:, enter, key:, snapshot).</summary>
public partial class MainWindow
{
    // ---- debug helpers (driven over the pipe) -----------------------------------

    public void SetQuery(string text)
    {
        if (!IsVisible) ShowLauncher();
        QueryBox.Text = text;
        QueryBox.CaretIndex = text.Length;
    }

    public void DebugEnter(bool ctrl, bool shift)
    {
        // Hidden means the selection is stale (left over from the last use); don't act on it.
        if (IsVisible) HandleEnter((ctrl ? ModifierKeys.Control : 0) | (shift ? ModifierKeys.Shift : 0));
    }

    public void DebugActions() { if (IsVisible) OpenActions(); }

    public void DebugBack() { if (IsVisible && InActionMode) Back(); }

    /// <summary>Presses a key chord such as "ctrl+shift+3", "ctrl+w", "ctrl+k" or "right" through the normal key handling.</summary>
    public void DebugKey(string chord)
    {
        if (!IsVisible) return;
        var parts = chord.Split('+');
        var mods = ModifierKeys.None;
        foreach (var part in parts[..^1])
            mods |= part switch { "ctrl" => ModifierKeys.Control, "shift" => ModifierKeys.Shift, _ => ModifierKeys.None };
        var name = parts[^1];
        if (name.Length == 1 && char.IsDigit(name[0])) name = "D" + name;
        if (!Enum.TryParse<Key>(name, ignoreCase: true, out var key)) { Log.Info($"debug key: unknown key '{name}'"); return; }
        HandleKey(key, mods);
    }

    public void SaveSnapshot(string path)
    {
        UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var root = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        // The background inside the chamfered outline (what the window region shows); the cut corners stay transparent.
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawGeometry(Background, null, ChamferBorder.Shape(new Rect(0, 0, ActualWidth, ActualHeight), FrameCut));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        Log.Info($"snapshot saved: {path}");
    }

    /// <summary><c>snapshot:preview</c> and <c>snapshot:image</c>: the preview beside the launcher, or the large image view,
    /// rendered to a PNG (nothing when it isn't shown).</summary>
    public void SaveSideSnapshot(bool image, string path)
    {
        Window? window = image ? (_imageView is { IsOpen: true } v ? v : null) : (_preview?.Shown is not null ? _preview : null);
        if (window?.Content is not FrameworkElement)
        {
            Log.Info($"snapshot: no {(image ? "image view" : "preview")} shown");
            return;
        }
        window.UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        bmp.Render(bg);
        // The window itself, so its adorner layer (the preview's text selection) is in the picture too.
        bmp.Render(window);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        Log.Info($"snapshot saved: {path}");
    }
}
