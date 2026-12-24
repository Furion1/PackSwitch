using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PackSwitch;

/// <summary>Pictures chosen by the user for a pack.</summary>
public static class Cover
{
    /// <summary>Black and white version, shown until the card is hovered.</summary>
    public static ImageSource? Gray(ImageSource? source)
    {
        if (source is not BitmapSource b) return null;
        var g = new FormatConvertedBitmap(b, PixelFormats.Gray8, null, 0);
        g.Freeze();
        return g;
    }

    public static ImageSource? Load(string? file, int width)
    {
        if (file is null) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            // OnLoad reads everything now, so the file is never kept locked.
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            b.DecodePixelWidth = width;
            b.UriSource = new Uri(file);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException) { return null; }
    }

    /// <summary>Shrinks a picture to a JPEG. Null when the file is not a readable picture.</summary>
    public static byte[]? ToJpeg(string file)
    {
        try
        {
            var frame = BitmapFrame.Create(new Uri(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            BitmapSource src = frame;
            if (frame.PixelWidth > 1920) src = new TransformedBitmap(frame, new ScaleTransform(1920.0 / frame.PixelWidth, 1920.0 / frame.PixelWidth));
            var enc = new JpegBitmapEncoder { QualityLevel = 88 };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException) { return null; }
    }
}
