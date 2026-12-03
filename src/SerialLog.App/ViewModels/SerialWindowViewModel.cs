using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SerialLog.App.Infrastructure;
using SerialLog.Core.Collaboration;
using SerialLog.Core.Commands;
using SerialLog.Core.Configuration;
using SerialLog.Core.Logging;
using SerialLog.Core.Serial;

namespace SerialLog.App.ViewModels;

public sealed class SerialWindowViewModel : ObservableObject, ICommandTarget, IRawCommandTarget, IDisposable
{
    private const int MaxBufferedLines = 5000;
    private const int MaxPendingLines = 10000;
    private const int LogFlushBatchSize = 500;
    private const int MaxPendingPersistLines = 100000;
    private const int PersistFlushBatchSize = 2000;
    private static readonly string[] CommonBaudRateOptions =
    [
        "1200",
        "2400",
        "4800",
        "9600",
        "19200",
        "38400",
        "57600",
        "115200",
        "230400",
        "460800",
        "921600",
        "1000000",
        "2000000"
    ];

    private readonly SerialPortSession _session;
    private readonly Queue<ReceivedLogLine> _pendingLines = [];
    private readonly object _pendingLinesLock = new();
    private readonly Queue<ReceivedLogLine> _pendingPersistLines = [];
    private readonly object _pendingPersistLinesLock = new();
    private readonly object _writerLock = new();
    private readonly IClock _clock;
    private readonly Func<IEnumerable<string>> _portNameProvider;
    private readonly Func<string, string>? _portLabelProvider;
    private readonly Action? _requestPortRefresh;
    private string? _openingPortName;
    internal string? ActiveLocalPortName => IsRemote ? null :
        IsConnected ? _session.PortName : IsConnectionPending ? _openingPortName : null;
    private RollingLogFileWriter? _writer;
    private string _title;
    private string? _portName;
    private int _baudRate = 115200;
    private bool _isSelectedForSend = true;
    private bool _autoSaveEnabled;
    private bool _hasAutoSaveBeenEnabled;
    private bool _startNewLogFileOnNextWrite;
    private string _statusText = "未连接";
    private string _saveStatusText = "未保存";
    private string _searchKeyword = string.Empty;
    private string _logRootDirectory = ApplicationDataPaths.LogDirectory;
    private long _maxLogFileBytes = WorkspaceConfig.DefaultMaxLogFileSizeMegabytes * 1024L * 1024L;
    private int _receiveSilenceReconnectSeconds;
    private string? _activeLogDirectory;
    private long _lineCount;
    private bool _shouldStayConnected;
    private Task _openTask = Task.CompletedTask;
    private CancellationTokenSource? _openCancellation;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private bool _transferred;
    private bool _isFirmwareBusy;
    public bool ShowSentCommands { get; set; } = true;
    internal string CommandResourceKey => IsRemote ? $"remote:{Id}" : $"串口:{_session.PortName}";
    public bool IsFirmwareBusy => _isFirmwareBusy;
    public bool CanChangeSerialSettings => IsLocalSerial && !IsFirmwareBusy;
    public string FirmwareTargetLabel => $"{Title} · {PortName ?? "未选择端口"} · {(IsFirmwareBusy ? "烧录中" : IsConnected ? "已连接" : "未连接")}";

    internal void SetFirmwareBusy(bool value)
    {
        if (!SetProperty(ref _isFirmwareBusy, value, nameof(IsFirmwareBusy))) return;
        if (!value && !IsConnected) _shouldStayConnected = false;
        OnPropertyChanged(nameof(CanSendCommands));
        OnPropertyChanged(nameof(CanChangeSerialSettings));
        OnPropertyChanged(nameof(ConnectionActionText));
        OnPropertyChanged(nameof(FirmwareTargetLabel));
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        ToggleConnectionCommand.RaiseCanExecuteChanged();
        StatusText = value ? "烧录中" : IsConnected ? "已连接" : "烧录结束，串口未连接，请手动重连";
    }

    internal async Task<IBinarySerialTransport> AcquireFirmwareTransportAsync(CancellationToken cancellationToken)
    {
        if (IsRemote || !IsFirmwareBusy) throw new InvalidOperationException("目标未进入本地烧录状态。");
        await _sendGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.Equals(_session.PortName, PortName, StringComparison.OrdinalIgnoreCase) || _session.BaudRate != BaudRate)
                throw new InvalidOperationException("窗口参数与实际连接不一致，请断开并重新连接后再烧录。");
            var lease = await _session.AcquireBinaryLeaseAsync(cancellationToken);
            if (!string.Equals(_session.PortName, PortName, StringComparison.OrdinalIgnoreCase) || _session.BaudRate != BaudRate)
            {
                await lease.DisposeAsync();
                throw new InvalidOperationException("串口参数尚未应用，请重新连接后再烧录。");
            }
            return lease;
        }
        finally { _sendGate.Release(); }
    }

    internal void AppendFirmwareDiagnostic(string message) => AppendLocalAndSharedLines(
        new[] { new ReceivedLogLine(_clock.Now, $"[SerialLog] [Ymodem] {message}") });
    public bool IsConnectionPending => _isConnectionAttemptPending;
    public bool WantsConnection => !_isDisposed && _shouldStayConnected;
    public Func<string, bool, CancellationToken, Task<bool>>? AcquirePortAsync { get; set; }
    public Func<string, Task>? StopTargetLoopsAsync { get; set; }
    private bool _isShared;
    public bool IsShared { get => _isShared; set => SetProperty(ref _isShared, value); }

    public async Task ReleaseForTransferAsync(string destination)
    {
        if (IsFirmwareBusy) throw new InvalidOperationException("目标串口正在烧录，不能转移。");
        _transferred = true;
        _shouldStayConnected = false;
        ++_connectionAttemptVersion;
        _openCancellation?.Cancel();
        if (StopTargetLoopsAsync is not null) await StopTargetLoopsAsync(Id);
        await _sendGate.WaitAsync();
        try
        {
            try { await _openTask; } catch { /* 打开失败仍需等待清理。 */ }
            Disconnect();
            await _session.WaitForDriverReleaseAsync();
            StatusText = $"串口已转移至 {destination}，不会自动重连";
        }
        finally { _sendGate.Release(); }
    }
    private DateTimeOffset _lastReconnectAttempt = DateTimeOffset.MinValue;
    private int _pageIndex;
    private int _pagePosition = -1;
    private string _ownerPcId = string.Empty;
    private string _ownerPcName = string.Empty;
    private string _ownerPcColor = string.Empty;
    private bool _isRemote;
    private bool _isRemoteOnline;
    private string _remoteWindowId = string.Empty;
    private Func<string, string, CancellationToken, Task>? _remoteCommandSender;
    private Func<string?>? _logSessionDirectoryProvider;
    private bool _isLogFlushScheduled;
    private bool _isPersistFlushScheduled;
    private Task? _persistTask;
    private long _droppedPersistLineCount;
    private bool _isDisposed;
    private int _connectionAttemptVersion;
    private bool _isConnectionAttemptPending;
    private int _baudRateChangeVersion;

    private bool _isLogAutoScrollPaused;
    private double _logHorizontalOffset;
    private double _logVerticalOffset;
    private bool _hasLogScrollPosition;
    public SerialWindowViewModel(
        string id,
        string title,
        IClock? clock = null,
        Func<IEnumerable<string>>? portNameProvider = null,
        bool refreshPortsOnCreate = true,
        Func<string, string>? portLabelProvider = null,
        Action? requestPortRefresh = null)
    {
        Id = id;
        _title = title;
        _clock = clock ?? new SystemClock();
        _portNameProvider = portNameProvider ?? SerialPort.GetPortNames;
        _portLabelProvider = portLabelProvider;
        _requestPortRefresh = requestPortRefresh;
        _session = new SerialPortSession(id, _clock);
        _session.LinesReceived += OnLinesReceived;
        _session.SharedLinesReceived += (_, lines) => SharedLinesReceived?.Invoke(this, lines);
        _session.StatusChanged += (_, status) => RunOnUi(() =>
        {
            if (!_isDisposed && !_transferred && !IsFirmwareBusy)
            {
                StatusText = status;
            }
        });
        _session.ConnectionStateChanged += (_, _) => RunOnUi(() =>
        {
            if (!_isDisposed)
            {
                NotifyConnectionStateChanged();
            }
        });
        RefreshPortsCommand = new RelayCommand(() =>
        {
            _requestPortRefresh?.Invoke();
            RefreshPorts();
        });
        ConnectCommand = new RelayCommand(Connect, () => !IsFirmwareBusy);
        DisconnectCommand = new RelayCommand(Disconnect, () => !IsFirmwareBusy);
        ToggleConnectionCommand = new RelayCommand(ToggleConnection, () => !IsFirmwareBusy);
        ClearCommand = new RelayCommand(Clear);
        ExportCommand = new RelayCommand(Export);
        if (refreshPortsOnCreate)
        {
            RefreshPorts();
        }
    }

    public event EventHandler<IReadOnlyList<ReceivedLogLine>>? LinesReceived;
    public event EventHandler<IReadOnlyList<ReceivedLogLine>>? SharedLinesReceived;

    public void SetLogSessionDirectoryProvider(Func<string?>? provider)
    {
        _logSessionDirectoryProvider = provider;
    }

    public string Id { get; }

    public static string CreateRemoteId(string pcId, string windowId)
    {
        return $"remote:{pcId}:{windowId}";
    }

    public static SerialWindowViewModel CreateRemote(
        CollaborationClientSnapshot client,
        CollaborationWindowSnapshot snapshot,
        Func<string, string, CancellationToken, Task>? sendCommandAsync,
        IClock? clock = null)
    {
        var window = new SerialWindowViewModel(
            CreateRemoteId(client.ConnectionId, snapshot.Id),
            snapshot.Title,
            clock,
            refreshPortsOnCreate: false);
        window.UpdateRemoteSnapshot(client, snapshot, sendCommandAsync);
        return window;
    }

    public int PageIndex
    {
        get => _pageIndex;
        set => SetProperty(ref _pageIndex, Math.Max(0, value));
    }

    public int PagePosition
    {
        get => _pagePosition;
        set => SetProperty(ref _pagePosition, value < 0 ? -1 : Math.Min(value, 5));
    }

    public ObservableCollection<string> AvailablePorts { get; } = [];
    public ObservableCollection<SerialPortChoice> PortChoices { get; } = [];

    public IReadOnlyList<string> BaudRateOptions => CommonBaudRateOptions;

    public TrimmableObservableCollection<LogLineViewModel> Lines { get; } = [];
    public bool IsLogAutoScrollPaused
    {
        get => _isLogAutoScrollPaused;
        set => SetProperty(ref _isLogAutoScrollPaused, value);
    }

    public double LogHorizontalOffset
    {
        get => _logHorizontalOffset;
        set => SetProperty(ref _logHorizontalOffset, Math.Max(0, value));
    }

    public double LogVerticalOffset
    {
        get => _logVerticalOffset;
        set => SetProperty(ref _logVerticalOffset, Math.Max(0, value));
    }

    public bool HasLogScrollPosition
    {
        get => _hasLogScrollPosition;
        set => SetProperty(ref _hasLogScrollPosition, value);
    }


    public RelayCommand RefreshPortsCommand { get; }

    public RelayCommand ConnectCommand { get; }

    public RelayCommand DisconnectCommand { get; }

    public RelayCommand ToggleConnectionCommand { get; }

    public RelayCommand ClearCommand { get; }

    public RelayCommand ExportCommand { get; }

    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value))
            {
                OnPropertyChanged(nameof(FirmwareTargetLabel));
                lock (_writerLock)
                {
                    _writer?.Dispose();
                    _writer = null;
                }
            }
        }
    }

    public string? PortName
    {
        get => _portName;
        set { if (!IsFirmwareBusy && SetProperty(ref _portName, value)) OnPropertyChanged(nameof(FirmwareTargetLabel)); }
    }

    public int BaudRate
    {
        get => _baudRate;
        set
        {
            if (IsFirmwareBusy || value <= 0)
            {
                return;
            }

            if (SetProperty(ref _baudRate, value))
            {
                OnPropertyChanged(nameof(BaudRateText));
                ApplyBaudRateToConnectedPort(value);
            }
        }
    }

    public string BaudRateText
    {
        get => BaudRate.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed > 0)
            {
                BaudRate = parsed;
                return;
            }

            StatusText = "波特率必须是大于 0 的整数";
            OnPropertyChanged();
        }
    }

    public bool IsSelectedForSend
    {
        get => _isSelectedForSend;
        set
        {
            if (value && !CanSendCommands)
            {
                return;
            }

            SetProperty(ref _isSelectedForSend, value);
        }
    }

    public bool AutoSaveEnabled
    {
        get => _autoSaveEnabled;
        set
        {
            if (IsRemote && !value)
            {
                return;
            }

            if (SetProperty(ref _autoSaveEnabled, value))
            {
                if (value)
                {
                    lock (_writerLock)
                    {
                        _startNewLogFileOnNextWrite = _hasAutoSaveBeenEnabled;
                        _hasAutoSaveBeenEnabled = true;
                    }
                }
                SaveStatusText = value ? "自动保存已开" : "未保存";
            }
        }
    }

    public string AutoSaveToolTip => IsRemote ? "保存远端日志到本机" : "自动保存日志";

    public Visibility AutoSaveToggleVisibility => Visibility.Visible;

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(ConnectionIndicatorBrush));
            }
        }
    }

    public string SaveStatusText
    {
        get => _saveStatusText;
        set => SetProperty(ref _saveStatusText, value);
    }

    public string SearchKeyword
    {
        get => _searchKeyword;
        set
        {
            if (SetProperty(ref _searchKeyword, value))
            {
                UpdateMatches();
            }
        }
    }

    public long LineCount
    {
        get => _lineCount;
        private set => SetProperty(ref _lineCount, value);
    }

    public bool IsRemote => _isRemote;

    public bool IsLocalSerial => !IsRemote;

    public bool CanSendCommands => !IsFirmwareBusy && (!IsRemote || _remoteCommandSender is not null);

    public bool CanSendRaw => IsLocalSerial;

    public CommandFormat ReceiveFormat
    {
        get => _session.ReceiveFormat;
        set
        {
            if (!CanChangeSerialSettings || _session.ReceiveFormat == value) return;
            _session.ReceiveFormat = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ReceiveFormatLabel));
        }
    }

    public string ReceiveFormatLabel => IsRemote ? string.Empty : ReceiveFormat == CommandFormat.Hex ? "HEX" : "文本";

    public string RemoteWindowId => _remoteWindowId;

    public bool IsConnected => IsRemote ? _isRemoteOnline : _session.IsConnected;

    public string ConnectionActionText => IsFirmwareBusy ? "烧录中" : IsConnected ? "断开" : "连接";

    public string OwnerPcId
    {
        get => _ownerPcId;
        set
        {
            if (SetProperty(ref _ownerPcId, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasOwnerBadge));
            }
        }
    }

    public string OwnerPcName
    {
        get => _ownerPcName;
        set
        {
            if (SetProperty(ref _ownerPcName, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(OwnerBadgeText));
                OnPropertyChanged(nameof(HasOwnerBadge));
            }
        }
    }

    public string OwnerPcColor
    {
        get => _ownerPcColor;
        set
        {
            if (SetProperty(ref _ownerPcColor, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(OwnerBorderBrush));
                OnPropertyChanged(nameof(OwnerHeaderBrush));
            }
        }
    }

    public string OwnerBadgeText => OwnerPcName;

    public bool HasOwnerBadge => !string.IsNullOrWhiteSpace(OwnerPcName);

    public string OwnerBorderBrush => string.IsNullOrWhiteSpace(OwnerPcColor) ? "#D7DEE8" : OwnerPcColor;

    public string OwnerHeaderBrush => CreateOwnerHeaderBrush(OwnerPcColor);

    public string ConnectionIndicatorBrush
    {
        get
        {
            if (StatusText.Contains("失败", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("占用", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("被占用", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("未检测", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("无效", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("必须", StringComparison.OrdinalIgnoreCase))
            {
                return "#F59E0B";
            }

            if (StatusText.Contains("等待数据", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("自动重连", StringComparison.OrdinalIgnoreCase) ||
                StatusText.Contains("正在连接", StringComparison.OrdinalIgnoreCase) ||
                (!IsRemote && IsConnected && !_session.IsReceiveVerified))
            {
                return "#F59E0B";
            }

            if (IsConnected || StatusText.Contains("已连接", StringComparison.OrdinalIgnoreCase))
            {
                return "#16A34A";
            }

            return "#DC2626";
        }
    }

    internal static string CreateOwnerHeaderBrush(string color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return "#F6F8FB";
        }

        var hex = color.Trim();
        if (hex.StartsWith("#", StringComparison.Ordinal))
        {
            hex = hex[1..];
        }

        if (hex.Length == 8)
        {
            hex = hex[2..];
        }

        if (hex.Length != 6 || hex.Any(ch => !Uri.IsHexDigit(ch)))
        {
            return "#F6F8FB";
        }

        return "#35" + hex.ToUpperInvariant();
    }

    private void EnsureWriter()
    {
        if (!AutoSaveEnabled || string.IsNullOrWhiteSpace(Title))
        {
            return;
        }

        _activeLogDirectory ??= _logSessionDirectoryProvider?.Invoke()
            ?? LogSessionPathFactory.CreateSessionDirectory(_logRootDirectory, _clock.Now);
        _writer ??= new RollingLogFileWriter(_activeLogDirectory, Title, _maxLogFileBytes, _clock);
        if (_startNewLogFileOnNextWrite)
        {
            _writer.StartNewFile();
            _startNewLogFileOnNextWrite = false;
        }
    }

    public async Task SendAsync(string payload, CancellationToken cancellationToken)
    {
        if (IsFirmwareBusy) throw new InvalidOperationException("串口正在烧录，普通发送已禁用。");
        if (IsRemote)
        {
            if (_remoteCommandSender is null || string.IsNullOrWhiteSpace(_remoteWindowId))
            {
                throw new InvalidOperationException("远程窗口未绑定协作发送器。");
            }

            await _remoteCommandSender(_remoteWindowId, payload, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsFirmwareBusy) throw new InvalidOperationException("串口正在烧录，普通发送已禁用。");
            if (_transferred) throw new InvalidOperationException("串口已转移，原窗口不可继续发送。");
            await _session.SendAsync(payload, cancellationToken).ConfigureAwait(false);
            RecordSentCommand(payload);
        }
        finally { _sendGate.Release(); }
    }

    public async Task SendRawAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (IsRemote) throw new InvalidOperationException("HEX 发送仅支持本地串口。");
        if (IsFirmwareBusy) throw new InvalidOperationException("串口正在烧录，普通发送已禁用。");
        if (payload.IsEmpty) throw new ArgumentException("HEX 内容不能为空。", nameof(payload));
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsFirmwareBusy) throw new InvalidOperationException("串口正在烧录，普通发送已禁用。");
            if (_transferred) throw new InvalidOperationException("串口已转移，原窗口不可继续发送。");
            if (_isDisposed) throw new ObjectDisposedException(nameof(SerialWindowViewModel));
            await _session.SendRawAsync(payload, cancellationToken).ConfigureAwait(false);
            if (ShowSentCommands)
            {
                OnLinesReceived(this, [new ReceivedLogLine(_clock.Now, $"[SerialLog] [发送 HEX] {HexCodec.Format(payload.Span)}")]);
            }
        }
        finally { _sendGate.Release(); }
    }

    public void Connect()
    {
        try
        {
            Connect(_logSessionDirectoryProvider?.Invoke());
        }
        catch (Exception exception)
        {
            _shouldStayConnected = false;
            StatusText = $"连接失败：日志目录不可用：{exception.Message}";
            SaveStatusText = "日志目录不可用";
        }
    }

    internal void RecordSentCommand(string payload)
    {
        if (!ShowSentCommands) return;
        var content = payload.TrimEnd('\r', '\n').Replace("\r", "\\r").Replace("\n", "\\n");
        AppendLocalAndSharedLines(new[] { new ReceivedLogLine(_clock.Now, $"[SerialLog] [发送] {content}") });
    }

    public void Connect(string? sharedLogSessionDirectory)
    {
        Connect(sharedLogSessionDirectory, isAutoReconnect: false);
    }

    private void Connect(string? sharedLogSessionDirectory, bool isAutoReconnect)
    {
        if (IsFirmwareBusy) return;
        if (IsRemote)
        {
            StatusText = IsConnected ? "远程已连接" : "远程未连接";
            return;
        }

        _shouldStayConnected = true;
        if (IsConnected)
        {
            StatusText = "已连接";
            return;
        }

        if (_isConnectionAttemptPending)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(PortName))
        {
            StatusText = "请选择端口";
            return;
        }

        BeginNewLogSession(sharedLogSessionDirectory);
        var attemptVersion = ++_connectionAttemptVersion;
        var portName = PortName;
        _openingPortName = portName;
        var baudRate = BaudRate;
        _isConnectionAttemptPending = true;
        StatusText = isAutoReconnect
            ? $"正在自动重连 {portName}..."
            : $"正在连接 {portName}...";
        _openCancellation?.Dispose();
        _openCancellation = new CancellationTokenSource();
        _openTask = OpenOwnedPortAsync(portName, baudRate, isAutoReconnect, attemptVersion, _openCancellation.Token);
        _ = _openTask.ContinueWith(
            task => RunOnUi(() => CompleteConnectionAttempt(
                attemptVersion,
                portName,
                isAutoReconnect,
                task)),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    private async Task OpenOwnedPortAsync(string portName, int baudRate, bool automatic, int version, CancellationToken cancellationToken)
    {
        if (AcquirePortAsync is not null && !await AcquirePortAsync(portName, automatic, cancellationToken))
        {
            _shouldStayConnected = false;
            throw new InvalidOperationException("串口由其他窗口占用，已保留原连接。");
        }
        if (version != _connectionAttemptVersion || _isDisposed) throw new OperationCanceledException();
        cancellationToken.ThrowIfCancellationRequested();
        _transferred = false;
        await Task.Run(() => _session.Open(portName, baudRate));
        if (version != _connectionAttemptVersion || _isDisposed) _session.Close();
    }

    private void CompleteConnectionAttempt(
        int attemptVersion,
        string portName,
        bool isAutoReconnect,
        Task task)
    {
        if (attemptVersion != _connectionAttemptVersion || _isDisposed)
        {
            return;
        }

        _isConnectionAttemptPending = false;
        if (task.IsCompletedSuccessfully && IsConnected)
        {
            StatusText = _session.IsReceiveVerified
                ? "已连接"
                : isAutoReconnect
                    ? "自动重连已打开，等待数据"
                    : "串口已打开，等待数据";
            NotifyConnectionStateChanged();
            return;
        }

        if (task.Exception?.GetBaseException() is Exception exception &&
            exception is not OperationCanceledException)
        {
            StatusText = ConnectionStatusText.FromException(portName, exception);
        }

        NotifyConnectionStateChanged();
    }

    public void Disconnect()
    {
        if (IsFirmwareBusy) return;
        if (IsRemote)
        {
            return;
        }

        _shouldStayConnected = false;
        _connectionAttemptVersion++;
        _openCancellation?.Cancel();
        _isConnectionAttemptPending = false;
        _session.Close();
        StatusText = "未连接";
        NotifyConnectionStateChanged();
    }

    public void ToggleConnection()
    {
        if (IsConnected)
        {
            Disconnect();
            return;
        }

        Connect();
    }

    public void TryAutoReconnect()
    {
        if (IsFirmwareBusy) return;
        if (IsRemote)
        {
            return;
        }

        if (!_shouldStayConnected || IsConnected || string.IsNullOrWhiteSpace(PortName))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (now - _lastReconnectAttempt < TimeSpan.FromSeconds(3))
        {
            return;
        }

        _lastReconnectAttempt = now;
        StatusText = "自动重连中";
        Connect(_logSessionDirectoryProvider?.Invoke(), isAutoReconnect: true);
    }

    public void Clear()
    {
        IsLogAutoScrollPaused = false;
        LogHorizontalOffset = 0;
        LogVerticalOffset = 0;
        HasLogScrollPosition = false;
        Lines.Clear();
        LineCount = 0;
    }

    public void Export()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出当前窗口日志",
            Filter = "Log files (*.log)|*.log|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = $"{Title}_{DateTime.Now:yyyyMMdd_HHmmss}.log"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        File.WriteAllLines(dialog.FileName, Lines.Select(line => line.Text));
        SaveStatusText = $"已导出 {Path.GetFileName(dialog.FileName)}";
    }

    public void RefreshPorts()
    {
        RefreshPorts(updateErrorStatus: true);
    }

    public void AutoRefreshPorts()
    {
        RefreshPorts(updateErrorStatus: false);
    }

    private void RefreshPorts(bool updateErrorStatus)
    {
        if (IsRemote)
        {
            return;
        }

        var selectedPort = PortName;
        string[] portNames;
        try
        {
            portNames = SerialLog.Core.Serial.PortInventory.SortNames(_portNameProvider());
        }
        catch (Exception ex)
        {
            UpdateAvailablePorts([], selectedPort);

            if (updateErrorStatus)
            {
                StatusText = $"刷新端口失败：{ex.Message}";
            }

            return;
        }

        var selectedPortReported = !string.IsNullOrWhiteSpace(selectedPort) &&
            portNames.Any(port => string.Equals(port, selectedPort, StringComparison.OrdinalIgnoreCase));

        UpdateAvailablePorts(portNames, selectedPort);

        if (string.IsNullOrWhiteSpace(selectedPort))
        {
            return;
        }

        if (!string.Equals(PortName, selectedPort, StringComparison.OrdinalIgnoreCase))
        {
            PortName = selectedPort;
        }

        if (IsConnected && !selectedPortReported)
        {
            StatusText = $"端口 {selectedPort} 未检测到";
        }
        else if (IsConnected && StatusText.Contains("未检测到", StringComparison.OrdinalIgnoreCase))
        {
            StatusText = "已连接";
        }
    }

    private void UpdateAvailablePorts(IEnumerable<string> portNames, string? selectedPort)
    {
        var desiredPorts = portNames
            .Where(port => !string.IsNullOrWhiteSpace(port))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(selectedPort) &&
            !desiredPorts.Contains(selectedPort, StringComparer.OrdinalIgnoreCase))
        {
            desiredPorts.Insert(0, selectedPort);
        }

        // 不能先 Clear：ComboBox 会把 SelectedItem 回写为 null，导致已连接端口短暂显示后消失。
        for (var index = AvailablePorts.Count - 1; index >= 0; index--)
        {
            if (!desiredPorts.Contains(AvailablePorts[index], StringComparer.OrdinalIgnoreCase))
            {
                AvailablePorts.RemoveAt(index);
            }
        }

        foreach (var port in desiredPorts)
        {
            if (!AvailablePorts.Contains(port, StringComparer.OrdinalIgnoreCase))
            {
                AvailablePorts.Add(port);
            }
        }

        // 原始 COM 名是绑定值；已选离线端口留在列表内，别名刷新只更新其显示文本。
        var choiceNames = desiredPorts.Select(port => string.Equals(port, selectedPort, StringComparison.OrdinalIgnoreCase)
            ? selectedPort! : port).ToArray();
        for (var index = PortChoices.Count - 1; index >= 0; index--)
            if (!choiceNames.Contains(PortChoices[index].Name, StringComparer.Ordinal)) PortChoices.RemoveAt(index);
        for (var index = 0; index < choiceNames.Length; index++)
        {
            var name = choiceNames[index];
            var label = _portLabelProvider?.Invoke(name) ?? name;
            var oldIndex = -1;
            for (var i = index; i < PortChoices.Count; i++)
                if (PortChoices[i].Name == name) { oldIndex = i; break; }
            if (oldIndex < 0) PortChoices.Insert(index, new SerialPortChoice(name, label));
            else
            {
                if (oldIndex != index) PortChoices.Move(oldIndex, index);
                PortChoices[index].Label = label;
            }
        }
    }

    public void ApplyLogRoot(string logRootDirectory)
    {
        WaitForPendingPersistence();
        lock (_writerLock)
        {
            _logRootDirectory = logRootDirectory;
            _writer?.Dispose();
            _writer = null;
            _activeLogDirectory = null;
            _startNewLogFileOnNextWrite = false;
        }
    }

    public int MaxLogFileSizeMegabytes => (int)(_maxLogFileBytes / (1024L * 1024L));

    public int ReceiveSilenceReconnectSeconds => _receiveSilenceReconnectSeconds;

    public void ApplyReceiveSilenceReconnectSeconds(int seconds)
    {
        if (seconds < 0 || seconds > WorkspaceConfig.MaxReceiveSilenceReconnectSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(seconds),
                $"无数据自动重连时间必须在 0～{WorkspaceConfig.MaxReceiveSilenceReconnectSeconds} 秒之间。");
        }

        _receiveSilenceReconnectSeconds = seconds;
        _session.ChangeReceiveSilenceTimeout(seconds == 0 ? null : TimeSpan.FromSeconds(seconds));
    }

    public void ApplyMaxLogFileSizeMegabytes(int maxMegabytes)
    {
        if (maxMegabytes < WorkspaceConfig.MinLogFileSizeMegabytes ||
            maxMegabytes > WorkspaceConfig.MaxAllowedLogFileSizeMegabytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMegabytes),
                $"日志文件上限必须在 {WorkspaceConfig.MinLogFileSizeMegabytes}～{WorkspaceConfig.MaxAllowedLogFileSizeMegabytes} MB 之间。");
        }

        var maxBytes = checked(maxMegabytes * 1024L * 1024L);
        WaitForPendingPersistence();
        lock (_writerLock)
        {
            _maxLogFileBytes = maxBytes;
            _writer?.Dispose();
            _writer = null;
        }
    }

    public void BeginNewLogSession(string? sessionDirectory = null)
    {
        WaitForPendingPersistence();
        lock (_writerLock)
        {
            _activeLogDirectory = string.IsNullOrWhiteSpace(sessionDirectory)
                ? LogSessionPathFactory.CreateSessionDirectory(_logRootDirectory, _clock.Now)
                : sessionDirectory;
            _writer?.Dispose();
            _writer = null;
            _startNewLogFileOnNextWrite = false;
        }
        if (AutoSaveEnabled)
        {
            SaveStatusText = $"日志目录：{_activeLogDirectory}";
        }
    }

    public void UpdateRemoteSnapshot(
        CollaborationClientSnapshot client,
        CollaborationWindowSnapshot snapshot,
        Func<string, string, CancellationToken, Task>? sendCommandAsync = null)
    {
        _isRemote = true;
        OnPropertyChanged(nameof(AutoSaveToolTip));
        OnPropertyChanged(nameof(AutoSaveToggleVisibility));
        _remoteWindowId = snapshot.Id;
        _remoteCommandSender = sendCommandAsync;
        if (!CanSendCommands)
        {
            IsSelectedForSend = false;
        }
        Title = snapshot.Title;
        UpdateAvailablePorts(
            string.IsNullOrWhiteSpace(snapshot.PortName) ? [] : [snapshot.PortName],
            snapshot.PortName);
        PortName = snapshot.PortName;
        BaudRate = snapshot.BaudRate;
        OwnerPcId = client.ConnectionId;
        OwnerPcName = $"{client.PcName} / {client.WorkspaceName}";
        OwnerPcColor = client.PcColor;
        LineCount = snapshot.LineCount;
        SetRemoteOnline(snapshot.IsConnected);
        OnPropertyChanged(nameof(IsRemote));
        OnPropertyChanged(nameof(ReceiveFormatLabel));
        OnPropertyChanged(nameof(IsLocalSerial));
        OnPropertyChanged(nameof(CanSendCommands));
        OnPropertyChanged(nameof(CanSendRaw));
        OnPropertyChanged(nameof(RemoteWindowId));
    }

    public void SetRemoteOnline(bool isOnline)
    {
        if (!IsRemote)
        {
            return;
        }

        _isRemoteOnline = isOnline;
        StatusText = isOnline ? "远程已连接" : "远程未连接";
        NotifyConnectionStateChanged();
    }

    public void AppendRemoteLine(ReceivedLogLine line)
    {
        QueueLines([line]);
    }

    private void OnLinesReceived(object? sender, IReadOnlyList<ReceivedLogLine> lines)
    {
        QueueLines(lines);
        LinesReceived?.Invoke(this, lines);
    }

    private void AppendLocalAndSharedLines(IReadOnlyList<ReceivedLogLine> lines)
    {
        OnLinesReceived(this, lines);
        SharedLinesReceived?.Invoke(this, lines);
    }

    private void QueueLines(IReadOnlyList<ReceivedLogLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        PersistLines(lines);

        var scheduleFlush = false;
        lock (_pendingLinesLock)
        {
            foreach (var line in lines)
            {
                _pendingLines.Enqueue(line);
            }

            // 界面繁忙时优先展示最新日志，避免待显示队列无限增长。
            while (_pendingLines.Count > MaxPendingLines)
            {
                _pendingLines.Dequeue();
            }

            if (!_isLogFlushScheduled)
            {
                _isLogFlushScheduled = true;
                scheduleFlush = true;
            }
        }

        if (scheduleFlush)
        {
            SchedulePendingLineFlush();
        }
    }

    private void PersistLines(IReadOnlyList<ReceivedLogLine> lines)
    {
        if (!AutoSaveEnabled || _isDisposed)
        {
            return;
        }

        if (Application.Current?.Dispatcher is null)
        {
            WriteLinesToLog(lines);
            return;
        }

        var scheduleFlush = false;
        lock (_pendingPersistLinesLock)
        {
            foreach (var line in lines)
            {
                if (_pendingPersistLines.Count >= MaxPendingPersistLines)
                {
                    _pendingPersistLines.Dequeue();
                    _droppedPersistLineCount++;
                }

                _pendingPersistLines.Enqueue(line);
            }

            if (!_isPersistFlushScheduled)
            {
                _isPersistFlushScheduled = true;
                scheduleFlush = true;
            }
        }

        if (scheduleFlush)
        {
            _persistTask = Task.Run(FlushPersistLines);
        }
    }

    private void FlushPersistLines()
    {
        while (true)
        {
            List<ReceivedLogLine> batch = new(PersistFlushBatchSize);
            long droppedLines;
            lock (_pendingPersistLinesLock)
            {
                while (_pendingPersistLines.Count > 0 && batch.Count < PersistFlushBatchSize)
                {
                    batch.Add(_pendingPersistLines.Dequeue());
                }

                droppedLines = _droppedPersistLineCount;
                _droppedPersistLineCount = 0;
                if (batch.Count == 0)
                {
                    _isPersistFlushScheduled = false;
                    return;
                }
            }

            WriteLinesToLog(batch);
            if (droppedLines > 0)
            {
                RunOnUi(() => SaveStatusText = $"日志写入过载，已跳过最早的 {droppedLines} 行");
            }
        }
    }

    private void WriteLinesToLog(IReadOnlyList<ReceivedLogLine> lines)
    {
        try
        {
            lock (_writerLock)
            {
                if (!AutoSaveEnabled)
                {
                    return;
                }

                EnsureWriter();
                _writer?.WriteLines(lines);
            }
        }
        catch (Exception ex)
        {
            RunOnUi(() => SaveStatusText = $"保存失败：{ex.Message}");
        }
    }

    private void WaitForPendingPersistence()
    {
        Task? persistTask;
        lock (_pendingPersistLinesLock)
        {
            persistTask = _persistTask;
        }

        if (persistTask is null ||
            persistTask.IsCompleted ||
            Task.CurrentId == persistTask.Id)
        {
            return;
        }

        try
        {
            persistTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            RunOnUi(() => SaveStatusText = $"等待日志写入完成失败：{ex.Message}");
        }
    }

    private void SchedulePendingLineFlush()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            FlushPendingLines();
            return;
        }

        dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)FlushPendingLines);
    }

    private void FlushPendingLines()
    {
        List<ReceivedLogLine> batch = new(LogFlushBatchSize);
        var scheduleNextBatch = false;

        lock (_pendingLinesLock)
        {
            while (_pendingLines.Count > 0 && batch.Count < LogFlushBatchSize)
            {
                batch.Add(_pendingLines.Dequeue());
            }

            if (_pendingLines.Count == 0)
            {
                _isLogFlushScheduled = false;
            }
            else
            {
                scheduleNextBatch = true;
            }
        }

        foreach (var line in batch)
        {
            AddLine(line);
        }

        Lines.RemoveFirst(Lines.Count - MaxBufferedLines);

        if (scheduleNextBatch)
        {
            SchedulePendingLineFlush();
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    private void AddLine(ReceivedLogLine line)
    {
        var item = new LogLineViewModel(line);
        item.IsMatch = IsMatch(item.Text);
        Lines.Add(item);
        LineCount++;
    }

    private void UpdateMatches()
    {
        foreach (var line in Lines)
        {
            line.IsMatch = IsMatch(line.Text);
        }
    }

    private bool IsMatch(string text)
    {
        return !string.IsNullOrWhiteSpace(SearchKeyword)
            && text.Contains(SearchKeyword, StringComparison.OrdinalIgnoreCase);
    }

    private void NotifyConnectionStateChanged()
    {
        OnPropertyChanged(nameof(FirmwareTargetLabel));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ConnectionActionText));
        OnPropertyChanged(nameof(ConnectionIndicatorBrush));
    }

    private void ApplyBaudRateToConnectedPort(int baudRate)
    {
        if (IsRemote || !IsConnected)
        {
            return;
        }

        var changeVersion = ++_baudRateChangeVersion;
        _ = Task.Run(() => _session.ChangeBaudRate(baudRate)).ContinueWith(
            task => RunOnUi(() =>
            {
                if (changeVersion != _baudRateChangeVersion || _isDisposed || task.IsCompletedSuccessfully)
                {
                    return;
                }

                // 驱动未接受修改时恢复显示，不通过 Setter 再次触发串口写入。
                if (IsConnected)
                {
                    _baudRate = _session.BaudRate;
                    OnPropertyChanged(nameof(BaudRate));
                    OnPropertyChanged(nameof(BaudRateText));
                }
                StatusText = $"更新波特率失败：{task.Exception?.GetBaseException().Message}";
            }),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        _isDisposed = true;
        _shouldStayConnected = false;
        _openCancellation?.Cancel();
        ++_connectionAttemptVersion;
        _session.Dispose();
        WaitForPendingPersistence();

        lock (_writerLock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
