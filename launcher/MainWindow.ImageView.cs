using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>The launcher window: a clipboard image shown large (<see cref="ImageViewWindow"/>). The launcher keeps the
/// keyboard while it's open and hands it every key; it closes with the launcher.</summary>
public partial class MainWindow
{
    private ImageViewWindow? _imageView;
    private long _imageViewRequest;

    private bool ImageViewOpen => _imageView is { IsOpen: true };

    /// <summary>The selected row is a clipboard image (Space shows it large).</summary>
    private bool ImageRowSelected => !InActionMode && Results.SelectedItem is ResultItem
    {
        ContentPreview: { Full: not null, Entry.Kind: ClipboardKind.Image },
    };

    /// <summary>Shows <paramref name="target"/>'s image large; its full-size file is read off the UI thread.</summary>
    internal async void OpenImageView(ClipboardPreviewTarget target)
    {
        if (!IsVisible || _hiding || target.Full is not { } load) return;
        if (PrivateView) return;
        Explain("View image", new KeyChord(Key.Space, ModifierKeys.None));
        long request = ++_imageViewRequest;
        System.Windows.Media.ImageSource? image;
        try { image = await Task.Run(load); }
        catch (Exception e)
        {
            Log.Error("image view: loading the image", e);
            image = null;
        }
        if (request != _imageViewRequest || !IsVisible || _hiding) return;
        if (image is null)
        {
            Log.Info("image view: the image file couldn't be read");
            return;
        }
        var entry = target.Entry;
        var label = entry.Width > 0 && entry.Height > 0 ? $"{entry.Width}×{entry.Height} px" : "Image";
        if (entry.Source is { Length: > 0 } source) label += " · " + source;
        if (_imageView is null)
        {
            _imageView = new ImageViewWindow(this);
            _imageView.Dismissed += () =>
            {
                Log.Info("image view: closed");
                if (IsVisible) AnnounceText("Image closed");
            };
        }
        try
        {
            _imageView.Open(image, label, _hwnd, Animations);
            Log.Info($"image view: opened ({label})");
            AnnounceText($"Image {label.Replace("×", " by ").Replace(" · ", ", from ")}, {_imageView.ZoomText}. " +
                "Plus and minus zoom, 1 actual size, 0 fit, Escape closes.");
        }
        catch (Exception e)
        {
            Log.Error("image view", e);
            _imageView.Dismiss(animate: false);
        }
    }

    /// <summary>A key while the image view is open: it takes them all.</summary>
    private void ImageViewKey(Key key, ModifierKeys mods)
    {
        if (_imageView is not { } view) return;
        if (view.HandleKey(key, mods)) AnnounceText(view.ZoomText);
    }

    private void CloseImageView()
    {
        _imageViewRequest++;
        _imageView?.Dismiss(animate: false);
    }
}
