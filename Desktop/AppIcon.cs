using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AirBridge.Desktop;

internal static class AppIcon
{
    private const string IconResourceName = "AirBridge.Assets.AirBridge.ico";

    public static Icon CreateTrayIcon()
    {
        using var stream = OpenIconStream();
        using var icon = new Icon(stream, new Size(32, 32));
        return (Icon)icon.Clone();
    }

    public static ImageSource CreateWindowIcon()
    {
        using var stream = OpenIconStream();
        var decoder = new IconBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        var bestFrame = decoder.Frames
            .OrderByDescending(frame => frame.PixelWidth)
            .First();
        bestFrame.Freeze();
        return bestFrame;
    }

    private static Stream OpenIconStream()
    {
        return typeof(AppIcon).Assembly.GetManifestResourceStream(IconResourceName)
            ?? throw new FileNotFoundException($"Embedded icon resource not found: {IconResourceName}");
    }
}
