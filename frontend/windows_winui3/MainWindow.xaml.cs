using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SuperWebClient.WinUI3.Models;
using SuperWebClient.WinUI3.Services;

namespace SuperWebClient.WinUI3;

public sealed partial class MainWindow : Window, INotifyPropertyChanged
{
    private const string GemvMethod = "gemv";
    private const string Conv2dMethod = "conv2d";
    private const string FreeContentMethod = "free_content";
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
    private ConversationPreview? _activeConversation;
    private string _connectionStatusText = "尚未连接主节点。点击左上 logo 可展开连接菜单。";
    private string _activeConversationTitle = "GEMV";
    private string _activeConversationSubtitle = "32K fixed vector route";
    private string _activeConversationInitials = "GV";
    private Brush _activeConversationAvatarBackground = new SolidColorBrush(ColorHelper.FromArgb(255, 79, 124, 245));
    private Brush _activeConversationAvatarForeground = new SolidColorBrush(Colors.White);
    private string _activeConversationDetailNote = "从通讯录里打开一个联系人，会自动创建对应方法的新对话。";
    private string _clusterHealthText = "等待连接后展示 worker / client 状态，以及本次会话的 task 摘要。";
    private string _footerStatusText = "未连接";
    private string _composerHintText = "点击主按钮发送固定 32K 向量请求。";
    private string _requestSummaryText = "GEMV 会话会发送 deterministic 32K vector；文本框仅在 free content 联系人下显示。";
    private string _primaryActionText = "Send 32K vector";
    private string _routeTitleText = "gemv";
    private string _routeDetailText = "size=large · object_id=(auto) · stream_id=(empty)";
    private Visibility _gemvSizeVisibility = Visibility.Visible;
    private Visibility _textComposerVisibility = Visibility.Collapsed;
    private Visibility _requestSummaryVisibility = Visibility.Visible;
    private Visibility _conv2dSettingsVisibility = Visibility.Collapsed;
    private Visibility _autoContentVisibility = Visibility.Collapsed;
    private Visibility _vectorSeedVisibility = Visibility.Visible;

    public MainWindow()
    {
        InitializeComponent();
        Title = "superweb-client";
        WindowBranding.Apply(this);

        SeedContacts();
        LoadBrandmarkImage();
        var initialConversation = EnsureConversationForContact(Contacts[0], activate: true);
        SeedWelcomeMessages(initialConversation);

        _autoTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _autoTimer.IsRepeating = true;
        _autoTimer.Tick += AutoTimer_Tick;

        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        if (Content is FrameworkElement root)
        {
            root.Loaded += Root_Loaded;
        }

        if (ConversationList.Items.Count > 0)
        {
            ConversationList.SelectedIndex = 0;
        }

        if (FirewallRuleScope.TryCreate(out var scope, out var firewallError))
        {
            _firewallScope = scope;
            AddSystemMessage("本次会话已临时打开 Windows Firewall 的 mDNS 规则。");
        }
        else if (!string.IsNullOrWhiteSpace(firewallError))
        {
            AddSystemMessage(
                "未能为 mDNS discovery 打开临时 Windows Firewall 规则。\n"
                + "如果 discovery 失败，请以管理员身份运行，或者在 logo 下拉里手动填写 host。\n"
                + firewallError);
        }
    }

    public ObservableCollection<ChatMessage> Messages { get; } = [];

    public ObservableCollection<ConversationPreview> Conversations { get; } = [];

    public ObservableCollection<ContactProfile> Contacts { get; } = [];

    public string ConnectionStatusText
    {
        get => _connectionStatusText;
        private set => SetProperty(ref _connectionStatusText, value);
    }

    public string ActiveConversationTitle
    {
        get => _activeConversationTitle;
        private set => SetProperty(ref _activeConversationTitle, value);
    }

    public string ActiveConversationSubtitle
    {
        get => _activeConversationSubtitle;
        private set => SetProperty(ref _activeConversationSubtitle, value);
    }

    public string ActiveConversationInitials
    {
        get => _activeConversationInitials;
        private set => SetProperty(ref _activeConversationInitials, value);
    }

    public Brush ActiveConversationAvatarBackground
    {
        get => _activeConversationAvatarBackground;
        private set => SetProperty(ref _activeConversationAvatarBackground, value);
    }

    public Brush ActiveConversationAvatarForeground
    {
        get => _activeConversationAvatarForeground;
        private set => SetProperty(ref _activeConversationAvatarForeground, value);
    }

    public string ActiveConversationDetailNote
    {
        get => _activeConversationDetailNote;
        private set => SetProperty(ref _activeConversationDetailNote, value);
    }

    public string ClusterHealthText
    {
        get => _clusterHealthText;
        private set => SetProperty(ref _clusterHealthText, value);
    }

    public string FooterStatusText
    {
        get => _footerStatusText;
        private set => SetProperty(ref _footerStatusText, value);
    }

    public string ComposerHintText
    {
        get => _composerHintText;
        private set => SetProperty(ref _composerHintText, value);
    }

    public string RequestSummaryText
    {
        get => _requestSummaryText;
        private set => SetProperty(ref _requestSummaryText, value);
    }

    public string PrimaryActionText
    {
        get => _primaryActionText;
        private set => SetProperty(ref _primaryActionText, value);
    }

    public string RouteTitleText
    {
        get => _routeTitleText;
        private set => SetProperty(ref _routeTitleText, value);
    }

    public string RouteDetailText
    {
        get => _routeDetailText;
        private set => SetProperty(ref _routeDetailText, value);
    }

    public Visibility TextComposerVisibility
    {
        get => _textComposerVisibility;
        private set => SetProperty(ref _textComposerVisibility, value);
    }

    public Visibility GemvSizeVisibility
    {
        get => _gemvSizeVisibility;
        private set => SetProperty(ref _gemvSizeVisibility, value);
    }

    public Visibility RequestSummaryVisibility
    {
        get => _requestSummaryVisibility;
        private set => SetProperty(ref _requestSummaryVisibility, value);
    }

    public Visibility Conv2dSettingsVisibility
    {
        get => _conv2dSettingsVisibility;
        private set => SetProperty(ref _conv2dSettingsVisibility, value);
    }

    public Visibility AutoContentVisibility
    {
        get => _autoContentVisibility;
        private set => SetProperty(ref _autoContentVisibility, value);
    }

    public Visibility VectorSeedVisibility
    {
        get => _vectorSeedVisibility;
        private set => SetProperty(ref _vectorSeedVisibility, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void LoadBrandmarkImage()
    {
        var imagePath = BrandingPaths.TryGetBrandImagePath();
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return;
        }

        BrandmarkImage.Source = new BitmapImage(new Uri(imagePath));
    }

    private void SeedContacts()
    {
        Contacts.Clear();
        Conversations.Clear();

        Contacts.Add(new ContactProfile
        {
            Key = GemvMethod,
            Title = "GEMV",
            Subtitle = "deterministic vector route",
            Description = "可在右侧选择 small / mid / large 三档矩阵，再发 deterministic 请求向量。",
            MethodKind = ContactMethodKind.Gemv,
            DefaultSize = "large",
            DefaultObjectId = string.Empty,
            Initials = "GV",
            AvatarBackground = GetBrush("AvatarBlueBrush"),
            AvatarForeground = GetBrush("AvatarLetterBrush"),
        });
        Contacts.Add(new ContactProfile
        {
            Key = Conv2dMethod,
            Title = "Conv2d",
            Subtitle = "artifact-first runtime",
            Description = "按 small / mid / large workload 发起 conv2d，请求结果通常会沉淀成 artifact。",
            MethodKind = ContactMethodKind.Conv2d,
            DefaultSize = "small",
            DefaultObjectId = "conv2d/small",
            Initials = "CV",
            AvatarBackground = GetBrush("AvatarOrangeBrush"),
            AvatarForeground = GetBrush("AvatarLetterBrush"),
        });
        Contacts.Add(new ContactProfile
        {
            Key = FreeContentMethod,
            Title = "Free Content",
            Subtitle = "text route / system overview",
            Description = "作为文本型入口保留。当前 main node 会返回系统概览，更适合控制面试探和可读性输出。",
            MethodKind = ContactMethodKind.FreeContent,
            DefaultSize = string.Empty,
            DefaultObjectId = string.Empty,
            Initials = "FC",
            AvatarBackground = GetBrush("AvatarTealBrush"),
            AvatarForeground = GetBrush("AvatarLetterBrush"),
        });
    }

    private ConversationPreview EnsureConversationForContact(ContactProfile contact, bool activate)
    {
        var existing = Conversations.FirstOrDefault(item => item.Key == contact.Key);
        if (existing is not null)
        {
            if (activate)
            {
                ActivateConversation(existing);
            }

            return existing;
        }

        var conversation = new ConversationPreview
        {
            Key = contact.Key,
            Title = contact.Title,
            Presence = contact.Subtitle,
            Snippet = contact.Description,
            Timestamp = "new",
            Initials = contact.Initials,
            AvatarBackground = contact.AvatarBackground,
            AvatarForeground = contact.AvatarForeground,
            DetailNote = contact.Description,
            MethodKind = contact.MethodKind,
            Size = contact.DefaultSize,
            ObjectId = contact.DefaultObjectId,
        };

        Conversations.Insert(0, conversation);
        AddContactIntro(conversation, contact);

        if (activate)
        {
            ActivateConversation(conversation);
        }

        return conversation;
    }

    private void AddContactIntro(ConversationPreview conversation, ContactProfile contact)
    {
        if (conversation.Transcript.Count > 0)
        {
            return;
        }

        AddMessageToConversation(
            conversation,
            alignment: HorizontalAlignment.Left,
            bubbleBackground: GetBrush("SystemBubbleBrush"),
            bubbleBorder: GetBrush("SystemBubbleBorderBrush"),
            foreground: GetBrush("PrimaryTextBrush"),
            header: "系统",
            body: contact.MethodKind switch
            {
                ContactMethodKind.Gemv => "这是 GEMV 联系人。\n右边栏可以切换 small / mid / large 矩阵规格，再由主按钮发起 deterministic vector 请求。",
                ContactMethodKind.Conv2d => "这是 Conv2d 联系人。\n你可以在右边栏选择 workload size，并从这里开启新的 conv2d 对话。",
                _ => "这是 Free Content 联系人。\n当前 cluster 会返回系统概览，适合作为控制面文本入口。",
            },
            meta: DateTime.Now.ToString("HH:mm"),
            avatarText: "SYS",
            avatarBackground: GetBrush("AvatarPinkBrush"),
            avatarForeground: GetBrush("AvatarLetterBrush"),
            avatarVisibility: Visibility.Visible,
            headerVisibility: Visibility.Visible);
    }

    private void SeedWelcomeMessages(ConversationPreview initialConversation)
    {
        ActivateConversation(initialConversation);
        AddSystemMessage(
            "WinUI 3 客户端现在按 Fluent Design 思路重排成三栏。\n"
            + "左边是最近会话 + 通讯录，中间是聊天流，右边固定放 automation。");
        AddSystemMessage(
            "connect to main node 已经收进左上 logo 下拉。\n"
            + "通讯录里的 GEMV / Conv2d / Free Content 都会各自开启对应方法的新对话。");
        AddSystemMessage(
            "自动发送默认每 1 秒触发一次，并且跟随当前会话方法。\n"
            + "iteration_count 表示集群侧重复执行次数，不是客户端重发次数。");
    }

    private void ActivateConversation(ConversationPreview conversation)
    {
        _activeConversation = conversation;
        conversation.BadgeText = string.Empty;
        conversation.BadgeVisibility = Visibility.Collapsed;

        ApplyConversationPresentation(conversation);
        Messages.Clear();
        foreach (var message in conversation.Transcript)
        {
            Messages.Add(message);
        }

        if (!ReferenceEquals(ConversationList.SelectedItem, conversation))
        {
            ConversationList.SelectedItem = conversation;
        }

        var matchingContact = Contacts.FirstOrDefault(item => item.Key == conversation.Key);
        if (matchingContact is not null && !ReferenceEquals(ContactList.SelectedItem, matchingContact))
        {
            ContactList.SelectedItem = matchingContact;
        }
    }

    private void ApplyConversationPresentation(ConversationPreview conversation)
    {
        ActiveConversationTitle = conversation.Title;
        ActiveConversationSubtitle = conversation.Presence;
        ActiveConversationInitials = conversation.Initials;
        ActiveConversationAvatarBackground = conversation.AvatarBackground;
        ActiveConversationAvatarForeground = conversation.AvatarForeground;
        ActiveConversationDetailNote = conversation.DetailNote;

        RefreshRouteState(conversation);
        ApplyConversationEditors(conversation);
    }

    private void RefreshRouteState(ConversationPreview conversation)
    {
        var routeLabel = conversation.MethodKind switch
        {
            ContactMethodKind.Gemv => "gemv",
            ContactMethodKind.Conv2d => "conv2d",
            _ => "free_content",
        };

        RouteTitleText = routeLabel;
        RouteDetailText =
            $"size={(string.IsNullOrWhiteSpace(conversation.Size) ? "(default)" : conversation.Size)}"
            + $" · object_id={(string.IsNullOrWhiteSpace(conversation.ObjectId) ? "(auto)" : conversation.ObjectId)}"
            + $" · stream_id={(string.IsNullOrWhiteSpace(conversation.StreamId) ? "(empty)" : conversation.StreamId)}";

        switch (conversation.MethodKind)
        {
            case ContactMethodKind.Gemv:
                ComposerHintText = "点击主按钮发送当前矩阵规格对应的 deterministic 向量请求。";
                RequestSummaryText = BuildGemvRequestSummary(conversation.Size);
                PrimaryActionText = "Send GEMV request";
                GemvSizeVisibility = Visibility.Visible;
                TextComposerVisibility = Visibility.Collapsed;
                RequestSummaryVisibility = Visibility.Visible;
                Conv2dSettingsVisibility = Visibility.Collapsed;
                AutoContentVisibility = Visibility.Collapsed;
                VectorSeedVisibility = Visibility.Visible;
                break;
            case ContactMethodKind.Conv2d:
                ComposerHintText = "Conv2d 会话会按右边栏 workload 规格发起请求。";
                RequestSummaryText = BuildConv2dRequestSummary(conversation.Size);
                PrimaryActionText = "Run conv2d";
                GemvSizeVisibility = Visibility.Collapsed;
                TextComposerVisibility = Visibility.Collapsed;
                RequestSummaryVisibility = Visibility.Visible;
                Conv2dSettingsVisibility = Visibility.Visible;
                AutoContentVisibility = Visibility.Collapsed;
                VectorSeedVisibility = Visibility.Collapsed;
                break;
            default:
                ComposerHintText = "输入一段文本，作为 free_content 请求入口发到 main node。";
                RequestSummaryText = "当前会话会把输入作为文本型请求入口；返回通常是可读的系统概览。";
                PrimaryActionText = "Send free content";
                GemvSizeVisibility = Visibility.Collapsed;
                TextComposerVisibility = Visibility.Visible;
                RequestSummaryVisibility = Visibility.Collapsed;
                Conv2dSettingsVisibility = Visibility.Collapsed;
                AutoContentVisibility = Visibility.Visible;
                VectorSeedVisibility = Visibility.Collapsed;
                break;
        }
    }

    private void ApplyConversationEditors(ConversationPreview conversation)
    {
        if (ObjectIdTextBox is not null && ObjectIdTextBox.Text != conversation.ObjectId)
        {
            ObjectIdTextBox.Text = conversation.ObjectId;
        }

        if (StreamIdTextBox is not null && StreamIdTextBox.Text != conversation.StreamId)
        {
            StreamIdTextBox.Text = conversation.StreamId;
        }

        if (conversation.MethodKind == ContactMethodKind.Conv2d && Conv2dSizeComboBox is not null)
        {
            var desiredSize = NormalizeConv2dSize(conversation.Size);
            foreach (var item in Conv2dSizeComboBox.Items)
            {
                if (item is ComboBoxItem comboItem
                    && string.Equals(comboItem.Content?.ToString(), desiredSize, StringComparison.OrdinalIgnoreCase))
                {
                    Conv2dSizeComboBox.SelectedItem = comboItem;
                    break;
                }
            }
        }

        if (conversation.MethodKind == ContactMethodKind.Gemv && GemvSizeComboBox is not null)
        {
            var desiredSize = NormalizeGemvSize(conversation.Size);
            foreach (var item in GemvSizeComboBox.Items)
            {
                if (item is ComboBoxItem comboItem
                    && string.Equals(comboItem.Content?.ToString(), desiredSize, StringComparison.OrdinalIgnoreCase))
                {
                    GemvSizeComboBox.SelectedItem = comboItem;
                    break;
                }
            }
        }
    }

    private void TouchActiveConversation(string snippet, string? detailNote = null)
    {
        if (_activeConversation is null)
        {
            return;
        }

        _activeConversation.Snippet = CollapsePreview(snippet);
        _activeConversation.Timestamp = DateTime.Now.ToString("HH:mm");
        if (!string.IsNullOrWhiteSpace(detailNote))
        {
            _activeConversation.DetailNote = detailNote;
        }

        ApplyConversationPresentation(_activeConversation);
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        await ConnectAsync();
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        StopAutoSend(logMessage: false);
        _backend.Disconnect();
        ConnectionStatusText = "尚未连接主节点。点击左上 logo 可展开连接菜单。";
        FooterStatusText = "未连接";
        ClusterHealthText = "等待连接后展示 worker / client 状态，以及本次会话的 task 摘要。";
        AddSystemMessage("已断开与主节点的连接。");
    }

    private async void PrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        await DispatchActiveConversationActionAsync(isAutomated: false);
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
            $"自动发送已启动。cadence={AutoSendCadenceSeconds:0.##}s，"
            + $"method={RouteTitleText}，iteration_count={iterationCount}");
    }

    private void StopAutoSendButton_Click(object sender, RoutedEventArgs e)
    {
        StopAutoSend(logMessage: true);
    }

    private void ConversationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConversationList.SelectedItem is ConversationPreview conversation)
        {
            ActivateConversation(conversation);
        }
    }

    private void ContactList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContactList.SelectedItem is ContactProfile contact)
        {
            EnsureConversationForContact(contact, activate: true);
        }
    }

    private void ObjectIdTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_activeConversation is null)
        {
            return;
        }

        _activeConversation.ObjectId = NormalizeOptionalText(ObjectIdTextBox.Text) ?? string.Empty;
        RefreshRouteState(_activeConversation);
    }

    private void StreamIdTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_activeConversation is null)
        {
            return;
        }

        _activeConversation.StreamId = NormalizeOptionalText(StreamIdTextBox.Text) ?? string.Empty;
        RefreshRouteState(_activeConversation);
    }

    private void GemvSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_activeConversation is null || _activeConversation.MethodKind != ContactMethodKind.Gemv)
        {
            return;
        }

        _activeConversation.Size = GetSelectedGemvSize();
        RefreshRouteState(_activeConversation);
    }

    private void Conv2dSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_activeConversation is null || _activeConversation.MethodKind != ContactMethodKind.Conv2d)
        {
            return;
        }

        var size = GetSelectedConv2dSize();
        _activeConversation.Size = size;
        if (string.IsNullOrWhiteSpace(_activeConversation.ObjectId) || _activeConversation.ObjectId.StartsWith("conv2d/", StringComparison.OrdinalIgnoreCase))
        {
            _activeConversation.ObjectId = $"conv2d/{size}";
            if (ObjectIdTextBox is not null && ObjectIdTextBox.Text != _activeConversation.ObjectId)
            {
                ObjectIdTextBox.Text = _activeConversation.ObjectId;
            }
        }

        RefreshRouteState(_activeConversation);
    }

    private void MessageActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        var targetPath = button.Tag as string;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            AddSystemMessage("当前消息没有可打开的下载位置。");
            return;
        }

        try
        {
            OpenDownloadLocation(targetPath);
        }
        catch (Exception ex)
        {
            AddSystemMessage($"打开下载位置失败：{ex.Message}");
        }
    }

    private async void AutoTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        try
        {
            await DispatchActiveConversationActionAsync(isAutomated: true);
        }
        catch (Exception ex)
        {
            StopAutoSend(logMessage: false);
            AddSystemMessage($"自动发送因错误而停止：{ex.Message}");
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

    private async Task DispatchActiveConversationActionAsync(bool isAutomated)
    {
        if (_activeConversation is null)
        {
            AddSystemMessage("先从左侧通讯录或最近会话里选中一个联系人。");
            return;
        }

        switch (_activeConversation.MethodKind)
        {
            case ContactMethodKind.Gemv:
                await SendFixedVectorAsync(isAutomated);
                break;
            case ContactMethodKind.Conv2d:
                await SendConv2dAsync(isAutomated);
                break;
            default:
                await SendManualContentAsync(isAutomated);
                break;
        }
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
                $"已连接到 {summary.Host}:{summary.Port}，来源 {summary.Source}。"
                + $" client_id={summary.ClientId}，worker_count={summary.WorkerCount}，client_count={summary.ClientCount}";
            FooterStatusText = $"已连接 {summary.Host}:{summary.Port}";
            ClusterHealthText =
                $"{summary.WorkerCount} 台 worker 在线，"
                + $"{summary.ClientCount} 个 client 已接入，"
                + $"client_id={summary.ClientId}";

            TouchActiveConversation(
                $"client_id={summary.ClientId} · {summary.WorkerCount} workers · {summary.ClientCount} clients",
                ConnectionStatusText);
            AddSystemMessage($"已连接 {summary.Host}:{summary.Port} · {summary.Source}");
        }
        catch (Exception ex)
        {
            AddSystemMessage($"连接失败：{ex.Message}");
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
            throw new InvalidOperationException("连接仍不可用。");
        }
    }

    private async Task SendFixedVectorAsync(bool isAutomated)
    {
        if (_activeConversation is null)
        {
            return;
        }

        var conversation = _activeConversation;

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

            var size = NormalizeGemvSize(conversation.Size);
            var vectorLength = ResolveGemvVectorLength(size);
            var objectId = ResolveObjectId(conversation);
            var streamId = ResolveStreamId(conversation);
            AddUserMessage(
                conversation,
                header: isAutomated ? "自动发送" : "我",
                body:
                $"发送 {GemvMethod}\n"
                + $"size={size}\n"
                + $"vector_length={vectorLength}\n"
                + $"seed=0x{vectorSeed:X16}\n"
                + $"iteration_count={iterationCount}\n"
                + $"object_id={(string.IsNullOrWhiteSpace(objectId) ? "(auto)" : objectId)}",
                meta: BuildRequestMeta(isAutomated));

            var summary = await _backend.SendFixedVectorAsync(
                clientName: GetClientName(),
                size: size,
                vectorSeed: vectorSeed,
                iterationCount: iterationCount,
                objectId: objectId,
                streamId: streamId,
                onAccepted: acknowledgement =>
                {
                    DispatcherQueue.TryEnqueue(() => AddRequestAcceptedMessage(conversation, acknowledgement));
                });

            AddClusterResponse(conversation, summary);
        }
        catch (Exception ex)
        {
            AddSystemMessage(conversation, $"GEMV 请求失败：{ex.Message}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task SendConv2dAsync(bool isAutomated)
    {
        if (_activeConversation is null)
        {
            return;
        }

        var conversation = _activeConversation;

        if (!TryParseIterationCount(out var iterationCount))
        {
            return;
        }

        await _sendGate.WaitAsync();
        try
        {
            await EnsureConnectedAsync();

            var size = NormalizeConv2dSize(conversation.Size);
            var shape = ResolveConv2dShape(size);
            var objectId = ResolveObjectId(conversation, $"conv2d/{size}");
            var streamId = ResolveStreamId(conversation);

            AddUserMessage(
                conversation,
                header: isAutomated ? "自动发送" : "我",
                body:
                $"运行 {Conv2dMethod}\n"
                + $"size={size}\n"
                + $"shape={shape.TensorH}x{shape.TensorW} · {shape.ChannelsIn}->{shape.ChannelsOut} · k={shape.KernelSize} · pad={shape.Padding} · stride={shape.Stride}\n"
                + $"iteration_count={iterationCount}",
                meta: BuildRequestMeta(isAutomated));

            var summary = await _backend.SendConv2dAsync(
                clientName: GetClientName(),
                size: size,
                shape: shape,
                iterationCount: iterationCount,
                objectId: objectId,
                streamId: streamId,
                onAccepted: acknowledgement =>
                {
                    DispatcherQueue.TryEnqueue(() => AddRequestAcceptedMessage(conversation, acknowledgement));
                });

            AddClusterResponse(conversation, summary);
        }
        catch (Exception ex)
        {
            AddSystemMessage(conversation, $"Conv2d 请求失败：{ex.Message}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task SendManualContentAsync(bool isAutomated)
    {
        if (_activeConversation is null)
        {
            return;
        }

        var conversation = _activeConversation;

        var content = isAutomated ? AutoContentTextBox.Text : ManualInputTextBox.Text;
        if (string.IsNullOrWhiteSpace(content))
        {
            AddSystemMessage(conversation, "还没有可发送的文本内容。");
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
                conversation,
                header: isAutomated ? "自动发送" : "我",
                body: content.Trim(),
                meta: $"{BuildRequestMeta(isAutomated)} method={FreeContentMethod} iteration_count={iterationCount}");

            var summary = await _backend.SendFreeContentAsync(
                clientName: GetClientName(),
                method: FreeContentMethod,
                content: content,
                iterationCount: iterationCount,
                objectId: ResolveObjectId(conversation),
                streamId: ResolveStreamId(conversation),
                onAccepted: acknowledgement =>
                {
                    DispatcherQueue.TryEnqueue(() => AddRequestAcceptedMessage(conversation, acknowledgement));
                });

            AddClusterResponse(conversation, summary);
            if (!isAutomated)
            {
                ManualInputTextBox.Text = string.Empty;
            }
        }
        catch (Exception ex)
        {
            AddSystemMessage(conversation, $"文本请求失败：{ex.Message}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void AddClusterResponse(ConversationPreview conversation, RequestSummary summary)
    {
        AddMessageToConversation(
            conversation,
            alignment: HorizontalAlignment.Left,
            bubbleBackground: GetBrush("PeerBubbleBrush"),
            bubbleBorder: GetBrush("PeerBubbleBorderBrush"),
            foreground: GetBrush("PrimaryTextBrush"),
            header: "主节点",
            body: summary.StatusCode == 200 ? BuildSuccessBody(summary) : $"status_code={summary.StatusCode}\n{summary.ErrorMessage}",
            meta:
                $"request_id={summary.RequestId} · method={summary.Method} · "
                + $"iteration_count={summary.IterationCount} · elapsed={summary.ElapsedMs}ms",
            avatarText: "SW",
            avatarBackground: GetBrush("AvatarTealBrush"),
            avatarForeground: GetBrush("AvatarLetterBrush"),
            avatarVisibility: Visibility.Visible,
            headerVisibility: Visibility.Visible);

        if (summary.ArtifactDownloaded && !string.IsNullOrWhiteSpace(summary.LocalArtifactPath))
        {
            AddMessageToConversation(
                conversation,
                alignment: HorizontalAlignment.Left,
                bubbleBackground: GetBrush("SystemBubbleBrush"),
                bubbleBorder: GetBrush("SystemBubbleBorderBrush"),
                foreground: GetBrush("PrimaryTextBrush"),
                header: "下载完成",
                body:
                    $"artifact 已保存到本地。\n{summary.LocalArtifactPath}",
                meta: DateTime.Now.ToString("HH:mm"),
                avatarText: "DL",
                avatarBackground: GetBrush("AvatarPinkBrush"),
                avatarForeground: GetBrush("AvatarLetterBrush"),
                avatarVisibility: Visibility.Visible,
                headerVisibility: Visibility.Visible,
                actionText: "打开下载位置",
                actionTargetPath: summary.LocalArtifactPath,
                actionVisibility: Visibility.Visible);
        }
        else if (summary.ResultArtifact is not null && !string.IsNullOrWhiteSpace(summary.ArtifactDownloadError))
        {
            AddSystemMessage(conversation, $"artifact 下载失败：{summary.ArtifactDownloadError}");
        }

        ClusterHealthText =
            $"{summary.WorkerCount} 台 worker，"
            + $"{summary.ClientCount} 个 client，"
            + $"最近 request_id={summary.RequestId}";
        if (ReferenceEquals(conversation, _activeConversation))
        {
            TouchActiveConversation(
                $"request_id={summary.RequestId} · {summary.Method} · status={summary.StatusCode}",
                string.IsNullOrWhiteSpace(summary.ClientId)
                    ? ConnectionStatusText
                    : $"client_id={summary.ClientId} · worker_count={summary.WorkerCount} · client_count={summary.ClientCount}");
        }
    }

    private string BuildSuccessBody(RequestSummary summary)
    {
        if (!string.IsNullOrWhiteSpace(summary.OutputText))
        {
            return summary.OutputText;
        }

        if (summary.Method == Conv2dMethod)
        {
            if (summary.ResultArtifact is not null)
            {
                return
                    $"status_code={summary.StatusCode}\n"
                    + $"output_length={summary.OutputLength}\n"
                    + $"artifact_id={summary.ResultArtifact.ArtifactId}\n"
                    + $"artifact_bytes={summary.ResultArtifact.SizeBytes}\n"
                    + $"artifact_host={summary.ResultArtifact.TransferHost}:{summary.ResultArtifact.TransferPort}";
            }

            if (summary.OutputValues.Count > 0)
            {
                var preview = string.Join(", ", summary.OutputValues.Take(8).Select(value => value.ToString("0.000000")));
                return
                    $"status_code={summary.StatusCode}\n"
                    + $"output_length={summary.OutputLength}\n"
                    + $"inline_preview=[{preview}]";
            }

            return $"status_code={summary.StatusCode}\nconv2d 已完成，但当前没有 inline output。";
        }

        if (summary.OutputValues.Count == 0)
        {
            return $"status_code={summary.StatusCode}\n请求已完成，但没有返回 float vector payload。";
        }

        var previewCount = Math.Min(8, summary.OutputValues.Count);
        var vectorPreview = string.Join(", ", summary.OutputValues.Take(previewCount).Select(value => value.ToString("0.000000")));
        return
            $"status_code={summary.StatusCode}\n"
            + $"iteration_count={summary.IterationCount}\n"
            + $"output_length={summary.OutputLength}\n"
            + $"preview=[{vectorPreview}]";
    }

    private void AddRequestAcceptedMessage(ConversationPreview conversation, RequestAcceptedSummary acknowledgement)
    {
        var acceptedAt = acknowledgement.AcceptedTimestampMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)acknowledgement.AcceptedTimestampMs).LocalDateTime.ToString("HH:mm:ss")
            : DateTime.Now.ToString("HH:mm:ss");

        AddMessageToConversation(
            conversation,
            alignment: HorizontalAlignment.Left,
            bubbleBackground: GetBrush("SystemBubbleBrush"),
            bubbleBorder: GetBrush("SystemBubbleBorderBrush"),
            foreground: GetBrush("PrimaryTextBrush"),
            header: "主节点已接受",
            body:
                $"task_id={acknowledgement.TaskId}\n"
                + $"method={acknowledgement.Method}\n"
                + $"size={(string.IsNullOrWhiteSpace(acknowledgement.Size) ? "(default)" : acknowledgement.Size)}\n"
                + "主节点已经受理请求，正在等待集群结果，请稍候。",
            meta: $"accepted {acceptedAt}",
            avatarText: "ACK",
            avatarBackground: GetBrush("AvatarPinkBrush"),
            avatarForeground: GetBrush("AvatarLetterBrush"),
            avatarVisibility: Visibility.Visible,
            headerVisibility: Visibility.Visible);
    }

    private void AddUserMessage(ConversationPreview conversation, string header, string body, string meta)
    {
        AddMessageToConversation(
            conversation,
            alignment: HorizontalAlignment.Right,
            bubbleBackground: GetBrush("ClusterGreenBrush"),
            bubbleBorder: GetBrush("ClusterGreenBorderBrush"),
            foreground: GetBrush("PrimaryTextBrush"),
            header: header,
            body: body,
            meta: meta,
            avatarText: "我",
            avatarBackground: GetBrush("ClusterGreenBrush"),
            avatarForeground: GetBrush("PrimaryTextBrush"),
            avatarVisibility: Visibility.Collapsed,
            headerVisibility: Visibility.Collapsed);
    }

    private void AddUserMessage(string header, string body, string meta)
    {
        if (_activeConversation is null)
        {
            return;
        }

        AddUserMessage(_activeConversation, header, body, meta);
    }

    private void AddSystemMessage(ConversationPreview conversation, string body)
    {
        AddMessageToConversation(
            conversation,
            alignment: HorizontalAlignment.Left,
            bubbleBackground: GetBrush("SystemBubbleBrush"),
            bubbleBorder: GetBrush("SystemBubbleBorderBrush"),
            foreground: GetBrush("PrimaryTextBrush"),
            header: "系统",
            body: body,
            meta: DateTime.Now.ToString("HH:mm"),
            avatarText: "SYS",
            avatarBackground: GetBrush("AvatarPinkBrush"),
            avatarForeground: GetBrush("AvatarLetterBrush"),
            avatarVisibility: Visibility.Visible,
            headerVisibility: Visibility.Visible);
    }

    private void AddSystemMessage(string body)
    {
        if (_activeConversation is null)
        {
            return;
        }

        AddSystemMessage(_activeConversation, body);
    }

    private void AddMessageToActiveConversation(
        HorizontalAlignment alignment,
        Brush bubbleBackground,
        Brush bubbleBorder,
        Brush foreground,
        string header,
        string body,
        string meta,
        string avatarText,
        Brush avatarBackground,
        Brush avatarForeground,
        Visibility avatarVisibility,
        Visibility headerVisibility)
    {
        if (_activeConversation is null)
        {
            return;
        }

        AddMessageToConversation(
            _activeConversation,
            alignment,
            bubbleBackground,
            bubbleBorder,
            foreground,
            header,
            body,
            meta,
            avatarText,
            avatarBackground,
            avatarForeground,
            avatarVisibility,
            headerVisibility);
        TouchActiveConversation($"{header}: {body}");
    }

    private void AddMessageToConversation(
        ConversationPreview conversation,
        HorizontalAlignment alignment,
        Brush bubbleBackground,
        Brush bubbleBorder,
        Brush foreground,
        string header,
        string body,
        string meta,
        string avatarText,
        Brush avatarBackground,
        Brush avatarForeground,
        Visibility avatarVisibility,
        Visibility headerVisibility,
        string actionText = "",
        string actionTargetPath = "",
        Visibility? actionVisibility = null)
    {
        var margin = alignment == HorizontalAlignment.Right
            ? new Thickness(110, 0, 0, 0)
            : new Thickness(0, 0, 110, 0);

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
            ActionText = actionText,
            ActionTargetPath = actionTargetPath,
            ActionVisibility = actionVisibility ?? (string.IsNullOrWhiteSpace(actionText) ? Visibility.Collapsed : Visibility.Visible),
            AvatarText = avatarText,
            AvatarBackground = avatarBackground,
            AvatarForeground = avatarForeground,
            AvatarVisibility = avatarVisibility,
            HeaderVisibility = headerVisibility,
        };

        conversation.Transcript.Add(message);
        conversation.Snippet = CollapsePreview($"{header}: {body}");
        conversation.Timestamp = DateTime.Now.ToString("HH:mm");

        if (ReferenceEquals(conversation, _activeConversation))
        {
            Messages.Add(message);
            if (MessagesView is not null)
            {
                MessagesView.ScrollIntoView(message);
            }
        }
        else
        {
            conversation.BadgeText = "新";
            conversation.BadgeVisibility = Visibility.Visible;
        }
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
            AddSystemMessage("自动发送已停止。");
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

        AddSystemMessage("Vector seed 必须是有效的 64-bit 无符号整数，例如 0x0FEDCBA987654321。");
        return false;
    }

    private bool TryParseIterationCount(out uint iterationCount)
    {
        if (uint.TryParse(IterationCountTextBox.Text, out iterationCount) && iterationCount > 0)
        {
            return true;
        }

        AddSystemMessage("iteration_count 必须是正整数。");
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

        AddSystemMessage("TCP 端口必须是 1 到 65535 之间的整数。");
        return null;
    }

    private string GetClientName()
    {
        return string.IsNullOrWhiteSpace(ClientNameTextBox.Text)
            ? "windows winui3 client"
            : ClientNameTextBox.Text.Trim();
    }

    private string? ResolveObjectId(ConversationPreview conversation, string? fallback = null)
    {
        return NormalizeOptionalText(ObjectIdTextBox.Text)
            ?? NormalizeOptionalText(conversation.ObjectId)
            ?? NormalizeOptionalText(fallback);
    }

    private string? ResolveStreamId(ConversationPreview conversation)
    {
        return NormalizeOptionalText(StreamIdTextBox.Text)
            ?? NormalizeOptionalText(conversation.StreamId);
    }

    private string GetSelectedGemvSize()
    {
        if (GemvSizeComboBox.SelectedItem is ComboBoxItem item && item.Content is string value)
        {
            return NormalizeGemvSize(value);
        }

        return NormalizeGemvSize(_activeConversation?.Size);
    }

    private string GetSelectedConv2dSize()
    {
        if (Conv2dSizeComboBox.SelectedItem is ComboBoxItem item && item.Content is string value)
        {
            return NormalizeConv2dSize(value);
        }

        return NormalizeConv2dSize(_activeConversation?.Size);
    }

    private static string NormalizeGemvSize(string? size)
    {
        return (size ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "small" => "small",
            "mid" => "mid",
            "medium" => "mid",
            _ => "large",
        };
    }

    private static uint ResolveGemvVectorLength(string? size)
    {
        return NormalizeGemvSize(size) switch
        {
            "small" => 4096U,
            "mid" => 16384U,
            _ => 32768U,
        };
    }

    private static string NormalizeConv2dSize(string? size)
    {
        return (size ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "mid" => "mid",
            "large" => "large",
            _ => "small",
        };
    }

    private static Conv2dRequestShape ResolveConv2dShape(string size)
    {
        return NormalizeConv2dSize(size) switch
        {
            "mid" => new Conv2dRequestShape(1024, 1024, 128, 256, 3, 1, 1),
            "large" => new Conv2dRequestShape(2048, 2048, 128, 256, 3, 1, 1),
            _ => new Conv2dRequestShape(256, 256, 32, 64, 3, 1, 1),
        };
    }

    private static string BuildConv2dRequestSummary(string? size)
    {
        var shape = ResolveConv2dShape(size ?? "small");
        return
            $"Conv2d 当前规格：{shape.TensorH}x{shape.TensorW} · {shape.ChannelsIn}->{shape.ChannelsOut} · "
            + $"k={shape.KernelSize} · pad={shape.Padding} · stride={shape.Stride}";
    }

    private static string BuildGemvRequestSummary(string? size)
    {
        var resolvedSize = NormalizeGemvSize(size);
        var vectorLength = ResolveGemvVectorLength(resolvedSize);
        return
            $"GEMV 当前矩阵规格：{resolvedSize} · request_vector_length={vectorLength} · "
            + "seed 会映射到 deterministic float32 request vector。";
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private string BuildRequestMeta(bool isAutomated)
    {
        var source = isAutomated ? "自动" : "手动";
        return $"{source} {DateTime.Now:HH:mm}";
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
            $"显示诊断：awareness={awareness}，window_dpi={windowDpi}，"
            + $"rasterization_scale={rasterizationScale:0.###}，"
            + RuntimeBootstrap.DescribeStartupState();
        if (awareness != "PerMonitorV2")
        {
            message += "\n当前模式下 Windows 可能会对整个应用做位图缩放，导致界面发虚。";
        }
        else
        {
            message +=
                "\nPerMonitorV2 理论上可以避免位图缩放。"
                + "如果界面仍然发虚，再检查 EXE 的 Compatibility -> High DPI 设置。";
        }

        return message;
    }

    private static void OpenDownloadLocation(string targetPath)
    {
        if (File.Exists(targetPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{targetPath}\"")
            {
                UseShellExecute = true,
            });
            return;
        }

        if (Directory.Exists(targetPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{targetPath}\"")
            {
                UseShellExecute = true,
            });
            return;
        }

        throw new FileNotFoundException("下载位置不存在。", targetPath);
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
                    AddSystemMessage($"读取显示诊断失败：{ex.Message}");
                }
            }))
        {
            _reportedDisplayDiagnostics = true;
            AddSystemMessage("无法把显示诊断排进 UI dispatcher。");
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

    private Brush GetBrush(string resourceKey)
    {
        return (Brush)Application.Current.Resources[resourceKey];
    }

    private static string CollapsePreview(string text)
    {
        var normalized = string.Join(
            " ",
            text
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Replace('\t', ' ')
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));

        return normalized.Length <= 72 ? normalized : $"{normalized[..69]}...";
    }

    private void SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return;
        }

        storage = value;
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
