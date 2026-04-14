using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SuperWebClient.WinUI3.Models;
using SuperWebClient.WinUI3.Services;

namespace SuperWebClient.WinUI3;

public sealed partial class MainWindow : Window, INotifyPropertyChanged
{
    private const string FixedMethod = "fixed_matrix_vector_multiplication";
    private const double AutoSendCadenceSeconds = 1.0;
    private static readonly nint DpiAwarenessContextUnaware = new(-1);
    private static readonly nint DpiAwarenessContextSystemAware = new(-2);
    private static readonly nint DpiAwarenessContextPerMonitorAware = new(-3);
    private static readonly nint DpiAwarenessContextPerMonitorAwareV2 = new(-4);
    private static readonly nint DpiAwarenessContextUnawareGdiScaled = new(-5);

    private readonly NativeClientBackend _backend = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly DispatcherQueueTimer _autoTimer;

    private FirewallRuleScope? _firewallScope;
    private bool _reportedDisplayDiagnostics;
    private string _connectionStatusText = "Not connected yet. Discover the main node or enter a host override.";

    public MainWindow()
    {
        InitializeComponent();
        Title = "superweb-client";
        WindowBranding.Apply(this);
        LoadBrandmarkImage();

        _autoTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _autoTimer.IsRepeating = true;
        _autoTimer.Tick += AutoTimer_Tick;

        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        if (Content is FrameworkElement root)
        {
            root.Loaded += Root_Loaded;
        }

        AddSystemMessage(
            "WinUI3 frontend is ready.\n"
            + "This UI behaves like a chat window: you can send the fixed 32K vector, type free-form content, or start an automatic sender.");
        AddSystemMessage(
            "The current cluster runtime only guarantees fixed_matrix_vector_multiplication.\n"
            + "Manual text requests are still useful for protocol debugging, even if the cluster responds with 'unsupported method'.");
        AddSystemMessage(
            "Automatic sending uses a built-in cadence of 1 second.\n"
            + "Iteration count controls how many times each cluster request is executed by compute backends, not how often the client resends messages.");

        if (FirewallRuleScope.TryCreate(out var scope, out var firewallError))
        {
            _firewallScope = scope;
            AddSystemMessage("Temporary Windows Firewall rules for mDNS discovery are active for this session.");
        }
        else if (!string.IsNullOrWhiteSpace(firewallError))
        {
            AddSystemMessage(
                "Unable to open temporary Windows Firewall rules for mDNS discovery.\n"
                + "If discovery fails, run the app with administrator rights or connect by entering the host directly.\n"
                + firewallError);
        }
    }

    private void LoadBrandmarkImage()
    {
        var imagePath = BrandingPaths.TryGetBrandImagePath();
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return;
        }

        BrandmarkImage.Source = new BitmapImage(new Uri(imagePath));
    }

    public ObservableCollection<ChatMessage> Messages { get; } = [];

    public string ConnectionStatusText
    {
        get => _connectionStatusText;
        private set
        {
            if (_connectionStatusText == value)
            {
                return;
            }

            _connectionStatusText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        await ConnectAsync();
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        StopAutoSend(logMessage: false);
        _backend.Disconnect();
        ConnectionStatusText = "Disconnected. Discover the main node or enter a host override to reconnect.";
        AddSystemMessage("Disconnected from the cluster.");
    }

    private async void SendManualTextButton_Click(object sender, RoutedEventArgs e)
    {
        await SendManualContentAsync(isAutomated: false);
    }

    private async void SendFixedVectorButton_Click(object sender, RoutedEventArgs e)
    {
        await SendFixedVectorAsync(isAutomated: false);
    }

    private void StartAutoSendButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseIterationCount(out var iterationCount))
        {
            return;
        }

        _autoTimer.Interval = TimeSpan.FromSeconds(AutoSendCadenceSeconds);
        _autoTimer.Start();
        AddSystemMessage(
            $"Automatic sending started. cadence={AutoSendCadenceSeconds:0.##}s "
            + $"mode={GetSelectedAutoKind()} iteration_count={iterationCount}");
    }

    private void StopAutoSendButton_Click(object sender, RoutedEventArgs e)
    {
        StopAutoSend(logMessage: true);
    }

    private async void AutoTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        try
        {
            switch (GetSelectedAutoKind())
            {
                case AutoRequestKind.FixedVector:
                    await SendFixedVectorAsync(isAutomated: true);
                    break;
                case AutoRequestKind.ManualText:
                    await SendManualContentAsync(isAutomated: true);
                    break;
            }
        }
        catch (Exception ex)
        {
            StopAutoSend(logMessage: false);
            AddSystemMessage($"Automatic sending stopped after an error: {ex.Message}");
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        StopAutoSend(logMessage: false);
        _backend.Dispose();
        _firewallScope?.Dispose();
        _sendGate.Dispose();
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (_reportedDisplayDiagnostics)
        {
            return;
        }

        QueueDisplayDiagnostics();
    }

    private void Root_Loaded(object sender, RoutedEventArgs e)
    {
        QueueDisplayDiagnostics();
    }

    private async Task ConnectAsync()
    {
        try
        {
            var summary = await _backend.ConnectAsync(
                clientName: GetClientName(),
                hostOverride: NormalizeOptionalText(HostOverrideTextBox.Text),
                portOverride: ParsePort());

            ConnectionStatusText =
                $"Connected to {summary.Host}:{summary.Port} via {summary.Source}. "
                + $"client_id={summary.ClientId} "
                + $"worker_count={summary.WorkerCount} client_count={summary.ClientCount}";
            AddSystemMessage(ConnectionStatusText);
        }
        catch (Exception ex)
        {
            AddSystemMessage($"Unable to connect: {ex.Message}");
        }
    }

    private async Task EnsureConnectedAsync()
    {
        if (_backend.IsConnected)
        {
            return;
        }

        await ConnectAsync();
        if (!_backend.IsConnected)
        {
            throw new InvalidOperationException("Connection is still unavailable.");
        }
    }

    private async Task SendFixedVectorAsync(bool isAutomated)
    {
        if (!TryParseVectorSeed(out var vectorSeed))
        {
            return;
        }
        if (!TryParseIterationCount(out var iterationCount))
        {
            return;
        }

        await _sendGate.WaitAsync();
        try
        {
            await EnsureConnectedAsync();

            AddUserMessage(
                header: isAutomated ? "Auto sender" : "You",
                body:
                $"Send {FixedMethod}\n"
                + $"vector_length=32768\n"
                + $"seed=0x{vectorSeed:X16}\n"
                + $"iteration_count={iterationCount}",
                meta: BuildRequestMeta(isAutomated));

            var summary = await _backend.SendFixedVectorAsync(
                clientName: GetClientName(),
                vectorSeed: vectorSeed,
                iterationCount: iterationCount,
                objectId: NormalizeOptionalText(ObjectIdTextBox.Text),
                streamId: NormalizeOptionalText(StreamIdTextBox.Text));

            AddClusterResponse(summary);
        }
        catch (Exception ex)
        {
            AddSystemMessage($"Fixed-vector request failed: {ex.Message}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task SendManualContentAsync(bool isAutomated)
    {
        var content = isAutomated ? AutoContentTextBox.Text : ManualInputTextBox.Text;
        if (string.IsNullOrWhiteSpace(content))
        {
            AddSystemMessage("There is no text to send yet.");
            return;
        }
        if (!TryParseIterationCount(out var iterationCount))
        {
            return;
        }

        var method = string.IsNullOrWhiteSpace(ManualMethodTextBox.Text) ? "free_content" : ManualMethodTextBox.Text.Trim();

        await _sendGate.WaitAsync();
        try
        {
            await EnsureConnectedAsync();

            AddUserMessage(
                header: isAutomated ? "Auto sender" : "You",
                body: content.Trim(),
                meta: $"{BuildRequestMeta(isAutomated)} method={method} iteration_count={iterationCount}");

            var summary = await _backend.SendFreeContentAsync(
                clientName: GetClientName(),
                method: method,
                content: content,
                iterationCount: iterationCount,
                objectId: NormalizeOptionalText(ObjectIdTextBox.Text),
                streamId: NormalizeOptionalText(StreamIdTextBox.Text));

            AddClusterResponse(summary);
            if (!isAutomated)
            {
                ManualInputTextBox.Text = string.Empty;
            }
        }
        catch (Exception ex)
        {
            AddSystemMessage($"Manual text request failed: {ex.Message}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void AddClusterResponse(RequestSummary summary)
    {
        var body = summary.StatusCode == 200
            ? BuildSuccessBody(summary)
            : $"status_code={summary.StatusCode}\n{summary.ErrorMessage}";
        AddMessage(
            alignment: HorizontalAlignment.Left,
            bubbleBackground: (Brush)Application.Current.Resources["PeerBubbleBrush"],
            bubbleBorder: (Brush)Application.Current.Resources["PeerBubbleBorderBrush"],
            foreground: new SolidColorBrush(Colors.Black),
            header: "Cluster",
            body: body,
            meta:
                $"request_id={summary.RequestId} method={summary.Method} "
                + $"client_id={summary.ClientId} iteration_count={summary.IterationCount} "
                + $"worker_count={summary.WorkerCount} client_count={summary.ClientCount}");
    }

    private string BuildSuccessBody(RequestSummary summary)
    {
        if (summary.OutputValues.Count == 0)
        {
            return $"status_code={summary.StatusCode}\nThe request completed without a float-vector payload.";
        }

        var previewCount = Math.Min(8, summary.OutputValues.Count);
        var preview = string.Join(", ", summary.OutputValues.Take(previewCount).Select(value => value.ToString("0.000000")));
        return
            $"status_code={summary.StatusCode}\n"
            + $"iteration_count={summary.IterationCount}\n"
            + $"output_length={summary.OutputValues.Count}\n"
            + $"preview=[{preview}]";
    }

    private void AddUserMessage(string header, string body, string meta)
    {
        AddMessage(
            alignment: HorizontalAlignment.Right,
            bubbleBackground: (Brush)Application.Current.Resources["ClusterGreenBrush"],
            bubbleBorder: (Brush)Application.Current.Resources["ClusterGreenBorderBrush"],
            foreground: new SolidColorBrush(Colors.White),
            header: header,
            body: body,
            meta: meta);
    }

    private void AddSystemMessage(string body)
    {
        AddMessage(
            alignment: HorizontalAlignment.Left,
            bubbleBackground: (Brush)Application.Current.Resources["SystemBubbleBrush"],
            bubbleBorder: (Brush)Application.Current.Resources["SystemBubbleBorderBrush"],
            foreground: new SolidColorBrush(Colors.Black),
            header: "System",
            body: body,
            meta: DateTime.Now.ToString("HH:mm:ss"));
    }

    private void AddMessage(
        HorizontalAlignment alignment,
        Brush bubbleBackground,
        Brush bubbleBorder,
        Brush foreground,
        string header,
        string body,
        string meta)
    {
        var margin = alignment == HorizontalAlignment.Right
            ? new Thickness(96, 0, 0, 12)
            : new Thickness(0, 0, 96, 12);

        var message = new ChatMessage
        {
            Header = header,
            Body = body,
            Meta = meta,
            ColumnIndex = alignment == HorizontalAlignment.Right ? 1 : 0,
            Alignment = alignment,
            OuterMargin = margin,
            BubbleBackground = bubbleBackground,
            BubbleBorder = bubbleBorder,
            Foreground = foreground,
        };

        Messages.Add(message);
        MessagesView.ScrollIntoView(message);
    }

    private void StopAutoSend(bool logMessage)
    {
        if (!_autoTimer.IsRunning)
        {
            return;
        }

        _autoTimer.Stop();
        if (logMessage)
        {
            AddSystemMessage("Automatic sending stopped.");
        }
    }

    private bool TryParseVectorSeed(out ulong vectorSeed)
    {
        var raw = NormalizeOptionalText(VectorSeedTextBox.Text) ?? "0x0FEDCBA987654321";
        var normalized = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
        if (ulong.TryParse(normalized, System.Globalization.NumberStyles.HexNumber, null, out vectorSeed))
        {
            return true;
        }

        AddSystemMessage("Vector seed must be a valid unsigned 64-bit integer, for example 0x0FEDCBA987654321.");
        return false;
    }

    private bool TryParseIterationCount(out uint iterationCount)
    {
        if (uint.TryParse(IterationCountTextBox.Text, out iterationCount) && iterationCount > 0)
        {
            return true;
        }

        AddSystemMessage("Iteration count must be a positive integer.");
        return false;
    }

    private int? ParsePort()
    {
        if (string.IsNullOrWhiteSpace(PortTextBox.Text))
        {
            return null;
        }

        if (int.TryParse(PortTextBox.Text.Trim(), out var port) && port is > 0 and <= 65535)
        {
            return port;
        }

        AddSystemMessage("TCP port must be an integer between 1 and 65535.");
        return null;
    }

    private AutoRequestKind GetSelectedAutoKind()
    {
        return AutoRequestKindComboBox.SelectedIndex == 1
            ? AutoRequestKind.ManualText
            : AutoRequestKind.FixedVector;
    }

    private string GetClientName()
    {
        return string.IsNullOrWhiteSpace(ClientNameTextBox.Text)
            ? "windows winui3 client"
            : ClientNameTextBox.Text.Trim();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private string BuildRequestMeta(bool isAutomated)
    {
        var source = isAutomated ? "auto" : "manual";
        return $"{source} {DateTime.Now:HH:mm:ss}";
    }

    private string BuildDisplayDiagnosticsMessage()
    {
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpiContext = windowHandle != IntPtr.Zero ? GetWindowDpiAwarenessContext(windowHandle) : IntPtr.Zero;
        var awareness = DescribeDpiAwareness(dpiContext);
        var windowDpi = windowHandle != IntPtr.Zero ? GetDpiForWindow(windowHandle) : 0U;
        var rasterizationScale = 0.0;
        if (Content is FrameworkElement root && root.XamlRoot is not null)
        {
            rasterizationScale = root.XamlRoot.RasterizationScale;
        }

        var message =
            $"Display diagnostics: awareness={awareness} window_dpi={windowDpi} "
            + $"rasterization_scale={rasterizationScale:0.###} "
            + $"{RuntimeBootstrap.DescribeStartupState()}";
        if (awareness != "PerMonitorV2")
        {
            message +=
                "\nWindows may bitmap-scale the app in this mode, which can make the whole UI look blurry.";
        }
        else
        {
            message +=
                "\nPer Microsoft guidance, PerMonitorV2 should avoid bitmap scaling. "
                + "If the app still looks blurry, check the EXE's Compatibility -> High DPI settings in Windows.";
        }

        return message;
    }

    private void QueueDisplayDiagnostics()
    {
        if (_reportedDisplayDiagnostics)
        {
            return;
        }

        if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (_reportedDisplayDiagnostics)
                {
                    return;
                }

                _reportedDisplayDiagnostics = true;
                try
                {
                    AddSystemMessage(BuildDisplayDiagnosticsMessage());
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"Unable to read display diagnostics: {ex.Message}");
                }
            }))
        {
            _reportedDisplayDiagnostics = true;
            AddSystemMessage("Unable to queue display diagnostics on the UI dispatcher.");
        }
    }

    private static string DescribeDpiAwareness(nint dpiContext)
    {
        if (AreDpiAwarenessContextsEqual(dpiContext, DpiAwarenessContextPerMonitorAwareV2))
        {
            return "PerMonitorV2";
        }
        if (AreDpiAwarenessContextsEqual(dpiContext, DpiAwarenessContextPerMonitorAware))
        {
            return "PerMonitor";
        }
        if (AreDpiAwarenessContextsEqual(dpiContext, DpiAwarenessContextSystemAware))
        {
            return "SystemAware";
        }
        if (AreDpiAwarenessContextsEqual(dpiContext, DpiAwarenessContextUnawareGdiScaled))
        {
            return "UnawareGdiScaled";
        }
        if (AreDpiAwarenessContextsEqual(dpiContext, DpiAwarenessContextUnaware))
        {
            return "Unaware";
        }

        return "Unknown";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint dpiContextA, nint dpiContextB);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
