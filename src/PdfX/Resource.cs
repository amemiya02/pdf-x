using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PdfX;

/// <summary>
/// The app's XAML resources, typed. Native AOT only knows a WinRT class it was told about: without the
/// attribute a cast like these may fail there, and only there. The build warns about the ones it sees
/// (CsWinRTAotWarningLevel), which leaves out patterns with properties, such as <c>is Button { Tag: null }</c>.
/// </summary>
internal static class Resource
{
    [DynamicWindowsRuntimeCast(typeof(Style))]
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>The app's icon, decoded for the size in DIPs it is shown at (sharp up to 300 %).</summary>
    public static ImageSource AppIcon(int size) => new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")))
    {
        DecodePixelWidth = size * 3, DecodePixelType = DecodePixelType.Physical,
    };
}
