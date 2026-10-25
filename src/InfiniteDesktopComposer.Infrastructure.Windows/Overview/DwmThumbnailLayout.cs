using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Overview;

public static class DwmThumbnailLayout
{
    public static bool TryFitAndClip(PixelRect body, PixelRect viewport, ThumbnailSize source, out PixelRect destination, out PixelRect? sourceCrop)
    {
        destination = default;
        sourceCrop = null;
        if (!body.IsUsable || !viewport.IsUsable || source.Width <= 0 || source.Height <= 0) return false;
        var scale = Math.Min((double)body.Width / source.Width, (double)body.Height / source.Height);
        var width = (long)Math.Floor(source.Width * scale);
        var height = (long)Math.Floor(source.Height * scale);
        if (width <= 0 || height <= 0) return false;
        width = Math.Min(width, body.Width);
        height = Math.Min(height, body.Height);
        var left = (int)(body.Left + (body.Width - width) / 2);
        var top = (int)(body.Top + (body.Height - height) / 2);
        var fitted = new PixelRect(left, top, (int)(left + width), (int)(top + height));
        var clipped = new PixelRect(Math.Max(fitted.Left, viewport.Left), Math.Max(fitted.Top, viewport.Top),
            Math.Min(fitted.Right, viewport.Right), Math.Min(fitted.Bottom, viewport.Bottom));
        if (!clipped.IsUsable) return false;
        destination = clipped;
        if (clipped != fitted)
        {
            sourceCrop = new PixelRect(
                (int)Math.Floor(((long)clipped.Left - fitted.Left) * (double)source.Width / width),
                (int)Math.Floor(((long)clipped.Top - fitted.Top) * (double)source.Height / height),
                Math.Min(source.Width, (int)Math.Ceiling(((long)clipped.Right - fitted.Left) * (double)source.Width / width)),
                Math.Min(source.Height, (int)Math.Ceiling(((long)clipped.Bottom - fitted.Top) * (double)source.Height / height)));
        }
        return true;
    }
}
