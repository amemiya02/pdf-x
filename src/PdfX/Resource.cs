using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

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

    [DynamicWindowsRuntimeCast(typeof(Brush))]
    [DynamicWindowsRuntimeCast(typeof(SolidColorBrush))]
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
