using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PdfX;

public static partial class Program
{
    private static Mutex? _instanceMutex;
    private static volatile bool _stopListening;
    private static volatile NamedPipeServerStream? _listenerPipe;

    private static readonly Lock RedirectGate = new();
    private static readonly List<LaunchArguments> EarlyRedirects = [];
    private static Action<LaunchArguments>? _redirected;

    /// <summary>
    /// Raised on a background thread when another pdf-x process hands over its command line.
    /// Launches forwarded before the window subscribes (Explorer opening several files at once)
    /// are held and delivered on subscription.
    /// </summary>
    public static event Action<LaunchArguments>? Redirected
    {
        add
        {
            LaunchArguments[] held;
            lock (RedirectGate)
            {
                _redirected += value;
                held = [.. EarlyRedirects];
                EarlyRedirects.Clear();
            }
            foreach (var launch in held) value?.Invoke(launch);
        }
        remove { lock (RedirectGate) _redirected -= value; }
    }

    private static void RaiseRedirected(LaunchArguments launch)
    {
        Action<LaunchArguments>? handler;
        lock (RedirectGate)
        {
            handler = _redirected;
            if (handler is null) { EarlyRedirects.Add(launch); return; }
        }
        handler(launch);
    }

    public static LaunchArguments Launch { get; private set; } = new();

    [STAThread]
    private static int Main(string[] args)
    {
        // An update that was cut off mid-way left a mix of two builds: put the previous one
        // back and start over from it, before anything else in the folder is loaded.
        if (UpdateInstaller.Recover(AppContext.BaseDirectory) && Environment.ProcessPath is { } self)
        {
            try
            {
                var again = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = false };
                foreach (string arg in args) again.ArgumentList.Add(arg);
                System.Diagnostics.Process.Start(again)?.Dispose();
                return 0;
            }
            catch (Exception)
            {
                // Could not relaunch: carry on in this process.
            }
        }

        Launch = LaunchArguments.Parse(args, Environment.CurrentDirectory);

        // One window per user session: a second launch forwards its files and exits, which is
        // what makes double-clicking a PDF feel instant once the app is running.
        if (!Launch.NewWindow)
        {
            _instanceMutex = new Mutex(initiallyOwned: true, InstanceName("mutex"), out bool first);
            if (!first && TryForward(Launch)) return 0;
            // Also listen when forwarding failed: the old instance is going away and this one takes over.
            StartListening();
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();

        // Settings decide the interface language, and that has to be known before any XAML loads.
        Services.Initialize();
        Strings.Use(Services.Settings.Current.Language);

        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }

    /// <summary>
    /// One instance per user session and per data directory: a portable copy pointed at its own
    /// data (PDFX_DATA_DIR) must not hand its files to the installed one.
    /// </summary>
    private static string InstanceName(string kind)
    {
        string name = $"pdf-x.{kind}.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        if (!WorkspacePaths.IsCustomRoot) return name;
        uint hash = 2166136261; // FNV-1a: stable across runs, unlike string.GetHashCode
        foreach (char c in WorkspacePaths.DefaultRoot.ToUpperInvariant()) hash = (hash ^ c) * 16777619;
        return $"{name}.{hash:x8}";
    }

    /// <summary>
    /// Starts a fresh copy of the app; the caller then closes this one. The mutex is given up
    /// first so the new process becomes the primary instance instead of forwarding to this one.
    /// </summary>
    /// <param name="open">The documents that were open, for a window that is not in the saved session.</param>
    public static void Restart(IReadOnlyList<string> open)
    {
        try
        {
            // Stop taking forwarded launches: this window is closing, and a file handed to it
            // now would be dropped. The new process's listener takes over within a moment.
            _stopListening = true;
            _listenerPipe?.Dispose();

            _instanceMutex?.Dispose();
            _instanceMutex = null;
            if (Environment.ProcessPath is { } exe)
            {
                var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
                // A window that opted out of single-instance must not be folded into another one.
                if (Launch.NewWindow)
                {
                    start.ArgumentList.Add("--new-window");
                    foreach (string file in open) start.ArgumentList.Add(file);
                }
                System.Diagnostics.Process.Start(start)?.Dispose();
            }
        }
        catch (Exception)
        {
            // Could not relaunch: the change still applies the next time the user starts the app.
        }
    }

    private static bool TryForward(LaunchArguments launch)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", InstanceName("pipe"), PipeDirection.Out);
            pipe.Connect(1500);
            AllowSetForegroundWindow(ASFW_ANY); // let the running instance come to the front
            var payload = Encoding.UTF8.GetBytes(string.Join('\n', launch.ToArguments()));
            pipe.Write(payload);
            pipe.Flush();
            return true;
        }
        catch (Exception)
        {
            return false; // the other instance is gone or hung: start normally
        }
    }

    private static void StartListening()
    {
        var thread = new Thread(() =>
        {
            while (!_stopListening)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(InstanceName("pipe"), PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                    _listenerPipe = pipe;
                    if (_stopListening) break;
                    pipe.WaitForConnection();
                    string text = ReadBounded(pipe);
                    var forwarded = text.Length == 0 ? [] : text.Split('\n');
                    RaiseRedirected(LaunchArguments.Parse(forwarded));
                }
                catch (Exception)
                {
                    if (_stopListening) break;
                    Thread.Sleep(200); // a broken client must not take the listener down
                }
            }
        })
        { IsBackground = true, Name = "pdf-x instance listener" };
        thread.Start();
    }

    /// <summary>A command line is small; cap the read so a stuck or hostile client cannot pin the listener.</summary>
    private static string ReadBounded(Stream pipe)
    {
        const int limit = 256 * 1024;
        var buffer = new byte[8192];
        using var all = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (all.Length < limit)
        {
            int n = pipe.ReadAsync(buffer, timeout.Token).AsTask().GetAwaiter().GetResult();
            if (n <= 0) break;
            all.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    private const uint ASFW_ANY = 0xFFFFFFFF;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
