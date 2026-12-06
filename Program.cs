using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Media.Audio;
using Windows.Media.Devices;

namespace DualLinkAudio
{
    internal enum ReceiverUiState
    {
        Waiting,
        Connecting,
        Connected,
        Paused
    }

    internal static class L10n
    {
        private static readonly bool IsZh =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

        public static string T(string zh, string en)
        {
            return IsZh ? zh : en;
        }
    }

    internal sealed class AppConfig
    {
        public string DeviceId;
        public string DeviceMac;
        public string DeviceName;
        public int RetryIntervalMs;
        public int MaxRetrySeconds;

        public AppConfig()
        {
            DeviceId = "";
            DeviceMac = "";
            DeviceName = "";
            RetryIntervalMs = 5000;
            MaxRetrySeconds = 30;
        }

        public bool HasTargetDevice()
        {
            return !string.IsNullOrEmpty(DeviceId) ||
                   !string.IsNullOrEmpty(DeviceMac) ||
                   !string.IsNullOrEmpty(DeviceName);
        }

        public static string ExtractMac(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return "";
            Match m = Regex.Match(deviceId, @"&([0-9A-Fa-f]{12})_");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            Match m2 = Regex.Match(deviceId, @"([0-9A-Fa-f]{12})");
            if (m2.Success) return m2.Groups[1].Value.ToUpperInvariant();
            return "";
        }

        public static AppConfig Load(string path)
        {
            AppConfig cfg = new AppConfig();
            if (!File.Exists(path))
            {
                cfg.Save(path);
                return cfg;
            }
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = line.Substring(0, idx).Trim();
                    string val = line.Substring(idx + 1).Trim();
                    if (key.Equals("DeviceId", StringComparison.OrdinalIgnoreCase)) cfg.DeviceId = val;
                    else if (key.Equals("DeviceMac", StringComparison.OrdinalIgnoreCase)) cfg.DeviceMac = val.ToUpperInvariant();
                    else if (key.Equals("DeviceName", StringComparison.OrdinalIgnoreCase)) cfg.DeviceName = val;
                    else if (key.Equals("RetryIntervalMs", StringComparison.OrdinalIgnoreCase))
                    {
                        int ms;
                        if (int.TryParse(val, out ms) && ms >= 2000 && ms <= 60000) cfg.RetryIntervalMs = ms;
                    }
                    else if (key.Equals("MaxRetrySeconds", StringComparison.OrdinalIgnoreCase))
                    {
                        int sec;
                        if (int.TryParse(val, out sec) && sec >= 5 && sec <= 3600) cfg.MaxRetrySeconds = sec;
                    }
                }
                if (string.IsNullOrEmpty(cfg.DeviceMac) && !string.IsNullOrEmpty(cfg.DeviceId))
                {
                    cfg.DeviceMac = ExtractMac(cfg.DeviceId);
                }
            }
            catch
            {
            }
            return cfg;
        }

        public void Save(string path)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# DualLinkAudio Configuration");
                sb.AppendLine("DeviceName=" + (DeviceName ?? ""));
                sb.AppendLine("DeviceMac=" + (DeviceMac ?? ""));
                sb.AppendLine("DeviceId=" + (DeviceId ?? ""));
                sb.AppendLine("RetryIntervalMs=" + RetryIntervalMs);
                sb.AppendLine("MaxRetrySeconds=" + MaxRetrySeconds);
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }

    internal sealed class SimpleLogger
    {
        private readonly string _logPath;
        private readonly object _lock = new object();
        private string _lastRepeatedMsg = "";
        private DateTime _lastRepeatedTime = DateTime.MinValue;

        public SimpleLogger(string logPath)
        {
            _logPath = logPath;
        }

        public void Info(string msg)
        {
            Write("INFO", msg, false);
        }

        public void Warn(string msg)
        {
            Write("WARN", msg, false);
        }

        public void Error(string msg)
        {
            Write("ERROR", msg, false);
        }

        public void RetryInfo(string msg)
        {
            Write("RETRY", msg, true);
        }

        private void Write(string level, string msg, bool deduplicate)
        {
            lock (_lock)
            {
                try
                {
                    DateTime now = DateTime.Now;
                    if (deduplicate)
                    {
                        if (msg == _lastRepeatedMsg && (now - _lastRepeatedTime).TotalMinutes < 10)
                        {
                            return;
                        }
                        _lastRepeatedMsg = msg;
                        _lastRepeatedTime = now;
                    }
                    else
                    {
                        _lastRepeatedMsg = "";
                    }

                    FileInfo fi = new FileInfo(_logPath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string backup = _logPath + ".old";
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(_logPath, backup);
                    }

                    string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}", now, level, msg, Environment.NewLine);
                    File.AppendAllText(_logPath, line, new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }
    }

    internal static class IconFactory
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon CreateTrayIcon(ReceiverUiState state)
        {
            int size = 32;
            using (Bitmap bmp = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color bgColor;
                if (state == ReceiverUiState.Connected)
                    bgColor = Color.FromArgb(255, 0, 120, 212);      // Windows Blue
                else if (state == ReceiverUiState.Paused)
                    bgColor = Color.FromArgb(255, 107, 114, 128);    // Neutral Gray
                else
                    bgColor = Color.FromArgb(255, 217, 119, 6);      // Amber (Waiting/Connecting)

                using (SolidBrush bg = new SolidBrush(bgColor))
                {
                    g.FillEllipse(bg, 1, 1, size - 2, size - 2);
                }

                // Draw crisp Bluetooth rune in center
                using (Pen pen = new Pen(Color.White, 2.2f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    PointF[] rune = new PointF[]
                    {
                        new PointF(11f, 11.5f),
                        new PointF(21f, 20.5f),
                        new PointF(16f, 25f),
                        new PointF(16f, 7f),
                        new PointF(21f, 11.5f),
                        new PointF(11f, 20.5f)
                    };
                    g.DrawLines(pen, rune);
                }

                // Small green badge when connected
                if (state == ReceiverUiState.Connected)
                {
                    using (SolidBrush border = new SolidBrush(Color.White))
                    using (SolidBrush dot = new SolidBrush(Color.FromArgb(255, 34, 197, 94)))
                    {
                        g.FillEllipse(border, 20, 20, 11, 11);
                        g.FillEllipse(dot, 21.5f, 21.5f, 8, 8);
                    }
                }
                else if (state == ReceiverUiState.Paused)
                {
                    // Diagonal slash for paused/stopped state
                    using (Pen slashBg = new Pen(bgColor, 4.2f))
                    using (Pen slash = new Pen(Color.FromArgb(255, 248, 113, 113), 2.4f))
                    {
                        slashBg.StartCap = LineCap.Round;
                        slashBg.EndCap = LineCap.Round;
                        slash.StartCap = LineCap.Round;
                        slash.EndCap = LineCap.Round;
                        g.DrawLine(slashBg, 7, 25, 25, 7);
                        g.DrawLine(slash, 7, 25, 25, 7);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "DualLinkAudio";

        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly string _logPath;
        private readonly SimpleLogger _log;
        private readonly AppConfig _config;
        private readonly SynchronizationContext _uiSync;

        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _reconnectItem;
        private readonly ToolStripMenuItem _pauseItem;
        private readonly ToolStripMenuItem _devicesItem;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly System.Windows.Forms.Timer _watchdogTimer;

        private Icon _iconConnected;
        private Icon _iconWaiting;
        private Icon _iconPaused;

        private AudioPlaybackConnection _connection;
        private string _activeDeviceId;
        private DeviceWatcher _watcher;

        private bool _isPaused;
        private bool _stoppedByTimeout;
        private bool _isAttemptingConnect;
        private bool _wasConnected;
        private bool _isExiting;
        private bool _isRerouting;
        private int _connectGeneration;
        private int _rerouteGeneration;
        private string _lastDefaultRenderId;
        private DateTime _retryWindowStart;
        private DateTime _lastAttemptEnd;

        public TrayAppContext()
        {
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _configPath = Path.Combine(_baseDir, "config.ini");
            _logPath = Path.Combine(_baseDir, "DualLinkAudio.log");
            _log = new SimpleLogger(_logPath);
            _config = AppConfig.Load(_configPath);
            _uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            _log.Info("DualLinkAudio starting. Target=" + (_config.HasTargetDevice() ? (_config.DeviceName + " (MAC=" + _config.DeviceMac + ")") : "(Unconfigured)"));

            _iconConnected = IconFactory.CreateTrayIcon(ReceiverUiState.Connected);
            _iconWaiting = IconFactory.CreateTrayIcon(ReceiverUiState.Waiting);
            _iconPaused = IconFactory.CreateTrayIcon(ReceiverUiState.Paused);

            _menu = new ContextMenuStrip();
            _menu.Opening += OnMenuOpening;

            _statusItem = new ToolStripMenuItem(L10n.T("状态：初始化中...", "Status: Initializing..."));
            _statusItem.Enabled = false;

            _reconnectItem = new ToolStripMenuItem(L10n.T("立即重连", "Reconnect Now"));
            _reconnectItem.Click += OnReconnectClick;

            _pauseItem = new ToolStripMenuItem(L10n.T("暂停自动连接", "Pause Auto-Connect"));
            _pauseItem.CheckOnClick = false;
            _pauseItem.Click += OnPauseToggleClick;

            _devicesItem = new ToolStripMenuItem(L10n.T("选择锁定设备", "Select Locked Device"));
            _devicesItem.DropDownItems.Add(new ToolStripMenuItem(L10n.T("正在扫描...", "Scanning...")) { Enabled = false });

            _autoStartItem = new ToolStripMenuItem(L10n.T("开机自启", "Start with Windows"));
            _autoStartItem.Click += OnAutoStartToggleClick;

            ToolStripMenuItem openLogItem = new ToolStripMenuItem(L10n.T("查看日志", "View Log"));
            openLogItem.Click += OnOpenLogClick;

            ToolStripMenuItem exitItem = new ToolStripMenuItem(L10n.T("退出", "Exit"));
            exitItem.Click += OnExitClick;

            _menu.Items.Add(_statusItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_reconnectItem);
            _menu.Items.Add(_pauseItem);
            _menu.Items.Add(_devicesItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_autoStartItem);
            _menu.Items.Add(openLogItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon();
            _notifyIcon.Icon = _iconWaiting;
            _notifyIcon.Text = TruncateTooltip("DualLinkAudio");
            _notifyIcon.ContextMenuStrip = _menu;
            _notifyIcon.Visible = true;
            _notifyIcon.DoubleClick += OnTrayDoubleClick;

            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            try
            {
                _lastDefaultRenderId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default) ?? "";
                MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultAudioRenderDeviceChanged;
            }
            catch (Exception ex)
            {
                _log.Warn("Failed to subscribe DefaultAudioRenderDeviceChanged: " + ex.Message);
            }

            StartDeviceWatcher();

            _retryWindowStart = DateTime.UtcNow;
            _lastAttemptEnd = DateTime.MinValue;

            _watchdogTimer = new System.Windows.Forms.Timer();
            _watchdogTimer.Interval = 1000;
            _watchdogTimer.Tick += OnWatchdogTick;
            _watchdogTimer.Start();

            if (_config.HasTargetDevice())
            {
                UpdateUiState(ReceiverUiState.Waiting, L10n.T("等待连接 " + _config.DeviceName, "Waiting for " + _config.DeviceName));
                TriggerConnectAsync(false, "Startup");
            }
            else
            {
                _isPaused = true;
                UpdateUiState(ReceiverUiState.Paused, "");
                ShowNotification(
                    "DualLinkAudio",
                    L10n.T("请右键托盘图标 -> \"选择锁定设备\" 选择要桥接的手机", "Right-click the tray icon -> \"Select Locked Device\" to choose your source device."),
                    ToolTipIcon.Info);
            }
        }

        private static Task<T> ToTask<T>(IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = (info, status) =>
            {
                if (status == AsyncStatus.Completed)
                {
                    try { tcs.TrySetResult(info.GetResults()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
                else if (status == AsyncStatus.Canceled)
                {
                    tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT AsyncOperation failed: " + status));
                }
            };
            return tcs.Task;
        }

        private static string TruncateTooltip(string text)
        {
            if (string.IsNullOrEmpty(text)) return "DualLinkAudio";
            if (text.Length <= 63) return text;
            return text.Substring(0, 60) + "...";
        }

        private void PostToUi(Action action)
        {
            if (_isExiting) return;
            _uiSync.Post(_ =>
            {
                if (!_isExiting) action();
            }, null);
        }

        private void ShowNotification(string title, string body, ToolTipIcon icon)
        {
            PostToUi(() =>
            {
                try
                {
                    _notifyIcon.ShowBalloonTip(3000, title, body, icon);
                }
                catch
                {
                }
            });
        }

        private void UpdateUiState(ReceiverUiState state, string detail)
        {
            PostToUi(() =>
            {
                if (state == ReceiverUiState.Connected)
                {
                    _notifyIcon.Icon = _iconConnected;
                    _statusItem.Text = L10n.T("状态：已连接 - " + _config.DeviceName, "Status: Connected - " + _config.DeviceName);
                    _notifyIcon.Text = TruncateTooltip(L10n.T("已连接：" + _config.DeviceName, "Connected: " + _config.DeviceName));
                }
                else if (state == ReceiverUiState.Paused)
                {
                    _notifyIcon.Icon = _iconPaused;
                    if (!_config.HasTargetDevice())
                    {
                        _statusItem.Text = L10n.T("状态：未选择设备（请在下方选择）", "Status: No device selected");
                        _notifyIcon.Text = TruncateTooltip(L10n.T("DualLinkAudio - 请右键选择设备", "DualLinkAudio - Select a device"));
                    }
                    else if (_stoppedByTimeout)
                    {
                        _statusItem.Text = L10n.T("状态：连接超时已停止 - " + _config.DeviceName, "Status: Stopped (Timeout) - " + _config.DeviceName);
                        _notifyIcon.Text = TruncateTooltip(L10n.T("连接超时已停止：" + _config.DeviceName, "Stopped (Timeout): " + _config.DeviceName));
                    }
                    else
                    {
                        _statusItem.Text = L10n.T("状态：已暂停 - " + _config.DeviceName, "Status: Paused - " + _config.DeviceName);
                        _notifyIcon.Text = TruncateTooltip(L10n.T("已暂停：" + _config.DeviceName, "Paused: " + _config.DeviceName));
                    }
                }
                else if (state == ReceiverUiState.Connecting)
                {
                    _notifyIcon.Icon = _iconWaiting;
                    _statusItem.Text = L10n.T("状态：正在连接 - " + _config.DeviceName, "Status: Connecting - " + _config.DeviceName);
                    _notifyIcon.Text = TruncateTooltip(L10n.T("正在连接：" + _config.DeviceName, "Connecting: " + _config.DeviceName));
                }
                else
                {
                    _notifyIcon.Icon = _iconWaiting;
                    _statusItem.Text = L10n.T("状态：" + detail, "Status: " + detail);
                    _notifyIcon.Text = TruncateTooltip(L10n.T("等待连接：" + _config.DeviceName, "Waiting: " + _config.DeviceName));
                }

                _pauseItem.Checked = _isPaused;
                _pauseItem.Text = _isPaused
                    ? L10n.T("恢复自动连接", "Resume Auto-Connect")
                    : L10n.T("暂停自动连接", "Pause Auto-Connect");
                _reconnectItem.Enabled = true;
            });
        }

        private void StartDeviceWatcher()
        {
            try
            {
                string selector = AudioPlaybackConnection.GetDeviceSelector();
                _watcher = DeviceInformation.CreateWatcher(selector);
                _watcher.Added += (w, info) =>
                {
                    if (!_isExiting && !_isPaused && IsTargetDevice(info.Id, info.Name))
                    {
                        _log.Info("DeviceWatcher Added target: " + info.Name);
                        PostToUi(() => TriggerConnectAsync(false, "DeviceAdded"));
                    }
                };
                _watcher.Updated += (w, update) =>
                {
                    if (!_isExiting && !_isPaused && IsTargetDevice(update.Id, ""))
                    {
                        PostToUi(() =>
                        {
                            if (_connection == null || _connection.State != AudioPlaybackConnectionState.Opened)
                            {
                                TriggerConnectAsync(false, "DeviceUpdated");
                            }
                        });
                    }
                };
                _watcher.Removed += (w, update) =>
                {
                    if (!_isExiting && IsTargetDevice(update.Id, ""))
                    {
                        _log.Warn("DeviceWatcher Removed target device.");
                        PostToUi(() =>
                        {
                            HandleDisconnectedIfNeeded(false);
                            DisposeConnection();
                        });
                    }
                };
                _watcher.Start();
            }
            catch (Exception ex)
            {
                _log.Error("StartDeviceWatcher failed: " + ex.Message);
            }
        }

        private bool IsTargetDevice(string id, string name)
        {
            if (!_config.HasTargetDevice()) return false;
            if (!string.IsNullOrEmpty(_config.DeviceId) &&
                string.Equals(id, _config.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!string.IsNullOrEmpty(_config.DeviceMac) &&
                !string.IsNullOrEmpty(id) &&
                id.IndexOf(_config.DeviceMac, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (!string.IsNullOrEmpty(_config.DeviceName) &&
                !string.IsNullOrEmpty(name) &&
                string.Equals(name, _config.DeviceName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private void OnDefaultAudioRenderDeviceChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
        {
            if (_isExiting || _isPaused || !_config.HasTargetDevice()) return;
            if (args == null || args.Role != AudioDeviceRole.Default) return;

            string newId = args.Id ?? "";
            if (string.Equals(newId, _lastDefaultRenderId, StringComparison.OrdinalIgnoreCase)) return;
            _lastDefaultRenderId = newId;

            int rerouteGen = Interlocked.Increment(ref _rerouteGeneration);
            _log.Info("Default audio output changed; scheduling silent re-route.");

            Task.Delay(900).ContinueWith(_ =>
            {
                PostToUi(() =>
                {
                    if (_isExiting || _isPaused || rerouteGen != _rerouteGeneration) return;
                    if (_wasConnected || (_connection != null && _connection.State == AudioPlaybackConnectionState.Opened))
                    {
                        _isRerouting = true;
                        ResetRetryWindow();
                        DisposeConnection();
                        Task.Delay(400).ContinueWith(__ =>
                        {
                            PostToUi(() =>
                            {
                                if (_isExiting || _isPaused || rerouteGen != _rerouteGeneration)
                                {
                                    _isRerouting = false;
                                    return;
                                }
                                TriggerConnectAsync(true, "OutputDeviceChanged");
                            });
                        });
                    }
                    else
                    {
                        ResetRetryWindow();
                        TriggerConnectAsync(true, "OutputDeviceChanged");
                    }
                });
            });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                _log.Info("System entering suspend; disposing active connection.");
                PostToUi(() =>
                {
                    _wasConnected = false;
                    DisposeConnection();
                    if (!_isPaused) UpdateUiState(ReceiverUiState.Waiting, L10n.T("休眠暂停", "Suspended"));
                });
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _log.Info("System resumed from sleep; scheduling reconnect.");
                PostToUi(() =>
                {
                    DisposeConnection();
                    if (!_isPaused && _config.HasTargetDevice())
                    {
                        ResetRetryWindow();
                        UpdateUiState(ReceiverUiState.Waiting, L10n.T("唤醒重连中...", "Reconnecting after wake..."));
                        Task.Delay(2000).ContinueWith(_ => PostToUi(() => TriggerConnectAsync(false, "PowerResume")));
                    }
                });
            }
        }

        private void ResetRetryWindow()
        {
            _retryWindowStart = DateTime.UtcNow;
            _lastAttemptEnd = DateTime.MinValue;
            _stoppedByTimeout = false;
        }

        private int GetRemainingRetryMs()
        {
            double elapsed = (DateTime.UtcNow - _retryWindowStart).TotalMilliseconds;
            return (int)((_config.MaxRetrySeconds * 1000) - elapsed);
        }

        private bool StopIfRetryTimedOut()
        {
            if (_isExiting || _isPaused) return true;
            if (_connection != null && _connection.State == AudioPlaybackConnectionState.Opened) return false;
            if (GetRemainingRetryMs() > 0) return false;

            _isPaused = true;
            _stoppedByTimeout = true;
            _isRerouting = false;
            Interlocked.Increment(ref _connectGeneration);
            _isAttemptingConnect = false;
            DisposeConnection();

            _log.Warn("Auto-connect timed out after " + _config.MaxRetrySeconds + "s; stopped retrying.");
            UpdateUiState(ReceiverUiState.Paused, _config.DeviceName);
            ShowNotification(
                L10n.T("DualLinkAudio 连接超时", "DualLinkAudio Connection Timed Out"),
                L10n.T(
                    _config.MaxRetrySeconds + "秒内未能连接 " + _config.DeviceName + "，已停止自动连接",
                    "Could not connect to " + _config.DeviceName + " within " + _config.MaxRetrySeconds + "s. Auto-connect stopped."),
                ToolTipIcon.Warning);
            return true;
        }

        private void OnWatchdogTick(object sender, EventArgs e)
        {
            if (_isExiting || _isPaused || !_config.HasTargetDevice()) return;
            if (_connection != null && _connection.State == AudioPlaybackConnectionState.Opened)
            {
                return;
            }
            if (StopIfRetryTimedOut()) return;
            if (_isAttemptingConnect) return;
            if ((DateTime.UtcNow - _lastAttemptEnd).TotalMilliseconds < _config.RetryIntervalMs) return;
            TriggerConnectAsync(false, "Watchdog");
        }

        private async void TriggerConnectAsync(bool forceReset, string reason)
        {
            if (_isExiting || _isPaused || !_config.HasTargetDevice()) return;
            if (!forceReset && StopIfRetryTimedOut()) return;
            if (_isAttemptingConnect && !forceReset) return;

            int gen = Interlocked.Increment(ref _connectGeneration);
            _isAttemptingConnect = true;

            try
            {
                if (forceReset)
                {
                    DisposeConnection();
                }

                if (_connection != null && _connection.State == AudioPlaybackConnectionState.Opened)
                {
                    OnConnectedState();
                    return;
                }

                string selector = AudioPlaybackConnection.GetDeviceSelector();
                DeviceInformationCollection devices = await ToTask(DeviceInformation.FindAllAsync(selector));

                if (_isExiting || _isPaused || gen != _connectGeneration) return;

                DeviceInformation target = null;
                foreach (DeviceInformation d in devices)
                {
                    if (IsTargetDevice(d.Id, d.Name))
                    {
                        target = d;
                        break;
                    }
                }

                if (target == null)
                {
                    _log.RetryInfo("Target device not found (" + _config.DeviceName + "), waiting...");
                    if (!StopIfRetryTimedOut())
                    {
                        UpdateUiState(ReceiverUiState.Waiting, L10n.T("未检测到 " + _config.DeviceName, "Not found: " + _config.DeviceName));
                    }
                    return;
                }

                // Update stored name/id if device was matched via MAC after rename
                bool cfgChanged = false;
                if (!string.Equals(_config.DeviceId, target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _config.DeviceId = target.Id;
                    string mac = AppConfig.ExtractMac(target.Id);
                    if (!string.IsNullOrEmpty(mac)) _config.DeviceMac = mac;
                    cfgChanged = true;
                }
                if (!string.IsNullOrEmpty(target.Name) && !string.Equals(_config.DeviceName, target.Name, StringComparison.Ordinal))
                {
                    _config.DeviceName = target.Name;
                    cfgChanged = true;
                }
                if (cfgChanged) _config.Save(_configPath);

                if (_connection == null || !string.Equals(_activeDeviceId, target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    DisposeConnection();
                    AudioPlaybackConnection conn = AudioPlaybackConnection.TryCreateFromId(target.Id);
                    if (conn == null)
                    {
                        _log.RetryInfo("TryCreateFromId returned null for " + target.Name);
                        if (!StopIfRetryTimedOut())
                        {
                            UpdateUiState(ReceiverUiState.Waiting, L10n.T("等待蓝牙就绪...", "Waiting for Bluetooth..."));
                        }
                        return;
                    }
                    _connection = conn;
                    _activeDeviceId = target.Id;
                    _connection.StateChanged += OnConnectionStateChanged;
                    _connection.Start();
                }

                if (_connection.State == AudioPlaybackConnectionState.Opened)
                {
                    OnConnectedState();
                    return;
                }

                UpdateUiState(ReceiverUiState.Connecting, _config.DeviceName);

                int remainingMs = GetRemainingRetryMs();
                if (remainingMs <= 0)
                {
                    StopIfRetryTimedOut();
                    return;
                }
                int waitMs = remainingMs < 12000 ? remainingMs : 12000;

                Task<AudioPlaybackConnectionOpenResult> openTask = ToTask(_connection.OpenAsync());
                Task completed = await Task.WhenAny(openTask, Task.Delay(waitMs));

                if (_isExiting || _isPaused || gen != _connectGeneration) return;

                if (completed != openTask)
                {
                    _log.RetryInfo("OpenAsync timed out (" + reason + "), resetting connection for next retry.");
                    DisposeConnection();
                    if (!StopIfRetryTimedOut())
                    {
                        UpdateUiState(ReceiverUiState.Waiting, L10n.T("等待重连 " + _config.DeviceName, "Waiting for " + _config.DeviceName));
                    }
                    return;
                }

                AudioPlaybackConnectionOpenResult res = await openTask;
                if (_isExiting || _isPaused || gen != _connectGeneration) return;

                if (res.Status == AudioPlaybackConnectionOpenResultStatus.Success ||
                    (_connection != null && _connection.State == AudioPlaybackConnectionState.Opened))
                {
                    _log.Info("Connected to " + _config.DeviceName + " (trigger=" + reason + ")");
                    OnConnectedState();
                }
                else
                {
                    string err = res.ExtendedError != null ? res.ExtendedError.Message : "None";
                    _log.RetryInfo("OpenAsync failed (" + reason + "): Status=" + res.Status + ", Err=" + err);
                    if (res.Status == AudioPlaybackConnectionOpenResultStatus.DeniedBySystem ||
                        res.Status == AudioPlaybackConnectionOpenResultStatus.UnknownFailure)
                    {
                        DisposeConnection();
                    }
                    if (!StopIfRetryTimedOut())
                    {
                        UpdateUiState(ReceiverUiState.Waiting, L10n.T("等待连接 " + _config.DeviceName, "Waiting for " + _config.DeviceName));
                    }
                }
            }
            catch (Exception ex)
            {
                _log.RetryInfo("Connect exception (" + reason + "): " + ex.Message);
                DisposeConnection();
                if (!_isPaused && !StopIfRetryTimedOut())
                {
                    UpdateUiState(ReceiverUiState.Waiting, L10n.T("等待连接 " + _config.DeviceName, "Waiting for " + _config.DeviceName));
                }
            }
            finally
            {
                if (gen == _connectGeneration)
                {
                    _isAttemptingConnect = false;
                    _lastAttemptEnd = DateTime.UtcNow;
                }
            }
        }

        private void OnConnectionStateChanged(AudioPlaybackConnection sender, object args)
        {
            if (_isExiting) return;
            AudioPlaybackConnectionState newState = sender.State;
            PostToUi(() =>
            {
                if (sender != _connection) return;
                _log.Info("Connection StateChanged -> " + newState);
                if (newState == AudioPlaybackConnectionState.Opened)
                {
                    OnConnectedState();
                }
                else
                {
                    HandleDisconnectedIfNeeded(false);
                }
            });
        }

        private void OnConnectedState()
        {
            bool silentReroute = _isRerouting;
            _isRerouting = false;
            _stoppedByTimeout = false;
            bool newlyConnected = !_wasConnected;
            _wasConnected = true;
            UpdateUiState(ReceiverUiState.Connected, _config.DeviceName);
            if (newlyConnected && !silentReroute)
            {
                ShowNotification(
                    L10n.T("DualLinkAudio 已连接", "DualLinkAudio Connected"),
                    L10n.T("已连接至 " + _config.DeviceName, "Audio bridge active for " + _config.DeviceName),
                    ToolTipIcon.Info);
            }
        }

        private void HandleDisconnectedIfNeeded(bool byUserPause)
        {
            bool silentReroute = _isRerouting;
            bool wasConn = _wasConnected;
            _wasConnected = false;

            if (_isPaused || byUserPause)
            {
                _isRerouting = false;
                UpdateUiState(ReceiverUiState.Paused, _config.DeviceName);
                if (wasConn)
                {
                    ShowNotification(
                        L10n.T("DualLinkAudio 已断开", "DualLinkAudio Disconnected"),
                        L10n.T("已手动暂停并断开 " + _config.DeviceName, "Paused and disconnected from " + _config.DeviceName),
                        ToolTipIcon.Info);
                }
            }
            else
            {
                if (wasConn)
                {
                    ResetRetryWindow();
                }
                UpdateUiState(ReceiverUiState.Waiting, L10n.T("已断开，正在等待重连...", "Disconnected, reconnecting..."));
                if (wasConn && !silentReroute)
                {
                    ShowNotification(
                        L10n.T("DualLinkAudio 已断开", "DualLinkAudio Disconnected"),
                        L10n.T(_config.DeviceName + " 已断开，将在后台自动重连", _config.DeviceName + " disconnected. Reconnecting in background..."),
                        ToolTipIcon.Warning);
                }
            }
        }

        private void DisposeConnection()
        {
            AudioPlaybackConnection conn = _connection;
            _connection = null;
            _activeDeviceId = null;
            if (conn != null)
            {
                try { conn.StateChanged -= OnConnectionStateChanged; } catch { }
                try { conn.Dispose(); } catch { }
            }
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    if (val == null) return false;
                    string exe = Application.ExecutablePath;
                    string s = val.ToString().Trim().Trim('"');
                    return string.Equals(s, exe, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegKey, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                        _log.Info("AutoStart enabled in HKCU\\Run.");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                        _log.Info("AutoStart disabled in HKCU\\Run.");
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error("SetAutoStart failed: " + ex.Message);
            }
        }

        private async void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _autoStartItem.Checked = IsAutoStartEnabled();
            _pauseItem.Checked = _isPaused;
            _pauseItem.Text = _isPaused
                ? L10n.T("恢复自动连接", "Resume Auto-Connect")
                : L10n.T("暂停自动连接", "Pause Auto-Connect");

            _devicesItem.DropDownItems.Clear();
            _devicesItem.DropDownItems.Add(new ToolStripMenuItem(L10n.T("扫描已配对设备...", "Scanning paired devices...")) { Enabled = false });

            try
            {
                string selector = AudioPlaybackConnection.GetDeviceSelector();
                DeviceInformationCollection devices = await ToTask(DeviceInformation.FindAllAsync(selector));

                PostToUi(() =>
                {
                    _devicesItem.DropDownItems.Clear();
                    if (devices.Count == 0)
                    {
                        _devicesItem.DropDownItems.Add(new ToolStripMenuItem(L10n.T("（无已配对蓝牙音频源设备）", "(No paired Bluetooth audio sources)")) { Enabled = false });
                        return;
                    }

                    foreach (DeviceInformation d in devices)
                    {
                        DeviceInformation captured = d;
                        ToolStripMenuItem item = new ToolStripMenuItem(captured.Name);
                        item.Checked = IsTargetDevice(captured.Id, captured.Name);
                        item.Click += (s, args) => SwitchLockedDevice(captured);
                        _devicesItem.DropDownItems.Add(item);
                    }
                });
            }
            catch (Exception ex)
            {
                _log.Warn("Enumerate devices for menu failed: " + ex.Message);
            }
        }

        private void SwitchLockedDevice(DeviceInformation dev)
        {
            _log.Info("Switching locked device to: " + dev.Name + " (" + dev.Id + ")");
            _config.DeviceId = dev.Id;
            _config.DeviceMac = AppConfig.ExtractMac(dev.Id);
            _config.DeviceName = dev.Name;
            _config.Save(_configPath);

            _isPaused = false;
            _wasConnected = false;
            ResetRetryWindow();
            DisposeConnection();
            UpdateUiState(ReceiverUiState.Connecting, _config.DeviceName);
            TriggerConnectAsync(true, "SwitchDevice");
        }

        private void OnReconnectClick(object sender, EventArgs e)
        {
            if (!_config.HasTargetDevice())
            {
                ShowNotification(
                    "DualLinkAudio",
                    L10n.T("请先右键托盘图标 -> \"选择锁定设备\" 选择已配对设备", "Please choose a device under \"Select Locked Device\" first."),
                    ToolTipIcon.Info);
                return;
            }
            _log.Info("User triggered manual reconnect.");
            _isPaused = false;
            ResetRetryWindow();
            TriggerConnectAsync(true, "ManualReconnect");
        }

        private void OnPauseToggleClick(object sender, EventArgs e)
        {
            if (!_config.HasTargetDevice())
            {
                ShowNotification(
                    "DualLinkAudio",
                    L10n.T("请先右键托盘图标 -> \"选择锁定设备\" 选择已配对设备", "Please choose a device under \"Select Locked Device\" first."),
                    ToolTipIcon.Info);
                return;
            }
            if (_isPaused)
            {
                _isPaused = false;
                ResetRetryWindow();
                _log.Info("User resumed auto-connect.");
                UpdateUiState(ReceiverUiState.Waiting, L10n.T("正在恢复连接...", "Resuming connection..."));
                TriggerConnectAsync(true, "UserResume");
            }
            else
            {
                _isPaused = true;
                _stoppedByTimeout = false;
                Interlocked.Increment(ref _connectGeneration);
                _isAttemptingConnect = false;
                _log.Info("User paused auto-connect.");
                DisposeConnection();
                HandleDisconnectedIfNeeded(true);
            }
        }

        private void OnTrayDoubleClick(object sender, EventArgs e)
        {
            OnPauseToggleClick(sender, e);
        }

        private void OnAutoStartToggleClick(object sender, EventArgs e)
        {
            bool next = !IsAutoStartEnabled();
            SetAutoStart(next);
            _autoStartItem.Checked = IsAutoStartEnabled();
        }

        private void OnOpenLogClick(object sender, EventArgs e)
        {
            try
            {
                if (!File.Exists(_logPath)) File.WriteAllText(_logPath, "", new UTF8Encoding(false));
                Process.Start("notepad.exe", "\"" + _logPath + "\"");
            }
            catch
            {
            }
        }

        private void OnExitClick(object sender, EventArgs e)
        {
            _isExiting = true;
            _log.Info("DualLinkAudio exiting by user request.");

            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
            try { MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultAudioRenderDeviceChanged; } catch { }
            try { _watchdogTimer.Stop(); _watchdogTimer.Dispose(); } catch { }
            try { if (_watcher != null) _watcher.Stop(); } catch { }

            DisposeConnection();

            try
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            catch { }

            try { if (_iconConnected != null) _iconConnected.Dispose(); } catch { }
            try { if (_iconWaiting != null) _iconWaiting.Dispose(); } catch { }
            try { if (_iconPaused != null) _iconPaused.Dispose(); } catch { }

            ExitThread();
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\DualLinkAudioSingleton", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext());
            }
        }
    }
}
