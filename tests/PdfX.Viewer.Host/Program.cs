using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PdfX.Viewer.Host;

public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--uia")) Environment.Exit(UiaProbe.Run(args));
        if (args.Contains("--uia-listen")) Environment.Exit(UiaProbe.Listen(args));
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }
}
