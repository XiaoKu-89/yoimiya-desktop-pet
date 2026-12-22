using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DrawingIcon = System.Drawing.Icon;
using Forms = System.Windows.Forms;

namespace XiaoGongPet;

public partial class MainWindow : Window
{
    private enum PetState
    {
        Idle,
        Reacting,
        Streak,
        Dragging,
        Falling,
        Landing,
        Extra
    }

    private static readonly int[] Sizes = { 140, 210, 340 };
    private static readonly string[] ReactionTypes = { "jump", "shy", "laugh" };
    private static readonly string[] ExtraTypes = { "wave", "think", "dance" };
    private static readonly string[] StreakTypes = { "jump", "shy", "laugh" };

    private const int DefaultSizeIndex = 1;
    private const double Gravity = 1800.0;
    private const double BounceFactor = 0.3;
    private const double MinBounceVel = 80.0;
    private const double FloatAmp = 5.0;
    private const double FloatSpeed = 1.4;
    private const double DragThresholdDip = 4.0;
    private const double ReactionDurMs = 1500.0;
    private const double ExtraDurMs = 2500.0;
    private const double LandDurMs = 500.0;
    private const double SizeReactDurMs = 1000.0;
    private const double StreakStepMs = 200.0;
    private const double StreakGapMs = 80.0;
    private const double StreakTotalMs = StreakStepMs * 3 + StreakGapMs * 2;
    private const double SleepyThresholdMs = 120000.0;
    private const double StreakWindowMs = 2000.0;
    private const int StreakCount = 3;
    private const int FrameIntervalMs = 33;

    private readonly PetSettings _settings;
    private readonly Queue<long> _clickTimes = new();
    private readonly Dictionary<string, string> _sprites = new(StringComparer.Ordinal)
    {
        ["idle_open"] = "01_idle/01_idle_open.png",
        ["idle_blink"] = "01_idle/02_idle_blink.png",
        ["jump"] = "02_click/01_jump.png",
        ["shy"] = "02_click/02_shy.png",
        ["laugh"] = "02_click/03_laugh.png",
        ["panic"] = "03_drag/01_panic.png",
        ["land"] = "03_drag/02_land.png",
        ["big_happy"] = "04_resize/01_big_happy.png",
        ["small_sad"] = "04_resize/02_small_sad.png",
        ["wave"] = "05_extra/01_wave.png",
        ["think"] = "05_extra/02_think.png",
        ["dance"] = "05_extra/03_dance.png"
    };

    private readonly Dictionary<string, BitmapSource> _spriteCache = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _timer;

    private PetState _state = PetState.Idle;
    private int _sizeIndex = DefaultSizeIndex;
    private IntPtr _hwnd;
    private double _winX;
    private double _winY;
    private double _velocityY;
    private double _groundY;
    private double _reactBaseY;
    private long _lastFrameTimestamp;
    private long _lastInteractionTimestamp = Stopwatch.GetTimestamp();

    private double _floatTime;
    private double _blinkTimerMs;
    private double _blinkIntervalMs;
    private bool _isBlinking;
    private double _blinkElapsedMs;
    private double _autoActionTimerMs;
    private double _autoActionIntervalMs;
    private double _reactTimerMs;
    private string _reactType = string.Empty;
    private double _extraTimerMs;
    private string _extraType = string.Empty;
    private double _landTimerMs;
    private double _streakTimerMs;
    private int _streakSpriteIndex = -1;

    private bool _isSleepy;
    private bool _pinned;
    private bool _pointerDown;
    private bool _isDragging;
    private long _dragCursorX;
    private long _dragCursorY;
    private long _pointerDownCursorX;
    private long _pointerDownCursorY;

    private bool _isExiting;
    private long _lastLoopErrorTimestamp;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private DrawingIcon? _trayIconImage;

    private int DisplaySize => Sizes[_sizeIndex];

    private double DpiScale
    {
        get
        {
            uint dpi = _hwnd != IntPtr.Zero ? NativeMethods.GetDpiForWindow(_hwnd) : 0;
            if (dpi == 0)
            {
                dpi = NativeMethods.GetDpiForSystem();
            }

            return dpi == 0 ? 1.0 : dpi / 96.0;
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        _settings = SettingsStore.Load();
        _sizeIndex = Math.Clamp(_settings.SizeIndex, 0, Sizes.Length - 1);
        _pinned = _settings.Pinned;

        Width = DisplaySize;
        Height = DisplaySize;
        _blinkIntervalMs = Rand(2000.0, 5500.0);
        _autoActionIntervalMs = Rand(18000.0, 50000.0);

        double scale = DpiScale;
        if (TryGetPrimaryWorkArea(out NativeMethods.RECT work))
        {
            int widthPx = (int)Math.Round(DisplaySize * scale);
            int heightPx = widthPx;
            _winX = work.Right - widthPx - (int)Math.Round(60.0 * scale);
            _winY = work.Bottom - heightPx - (int)Math.Round(60.0 * scale);
            Left = _winX / scale;
            Top = _winY / scale;
        }

        SetSprite("idle_open");
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(FrameIntervalMs)
        };
        _timer.Tick += GameLoop;

        CreateTrayIcon();
        Closing += OnWindowClosing;
        Application.Current.Exit += OnApplicationExit;
        DpiChanged += OnWindowDpiChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.RECT actual = ReadWindowRectPixels();
        _winX = actual.Left;
        _winY = actual.Top;

        bool restored = false;
        if (_settings.X is int savedX && _settings.Y is int savedY)
        {
            NativeMethods.RECT candidate = new()
            {
                Left = savedX,
                Top = savedY,
                Right = savedX + actual.Width,
                Bottom = savedY + actual.Height
            };
            if (NativeMethods.MonitorFromRect(ref candidate, NativeMethods.MonitorDefaultToNull) != IntPtr.Zero)
            {
                _winX = savedX;
                _winY = savedY;
                restored = true;
            }
        }

        if (!restored && TryGetPrimaryWorkArea(out NativeMethods.RECT work))
        {
            double scale = DpiScale;
            _winX = work.Right - actual.Width - (int)Math.Round(60.0 * scale);
            _winY = work.Bottom - actual.Height - (int)Math.Round(60.0 * scale);
        }

        MoveWindowTo(_winX, _winY, force: true);
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    private static string BaseDirectory => AppContext.BaseDirectory;

    private static string AssetDirectory => Path.Combine(BaseDirectory, "assets");

    private static double Rand(double min, double max)
    {
        return min + Random.Shared.NextDouble() * (max - min);
    }

    private static string Pick(string[] values)
    {
        return values[Random.Shared.Next(values.Length)];
    }

    private void ResetTransform()
    {
        SpriteRotate.Angle = 0.0;
        SpriteScale.ScaleX = 1.0;
        SpriteScale.ScaleY = 1.0;
        SpriteTranslate.X = 0.0;
        SpriteTranslate.Y = 0.0;
    }

    private void SetSprite(string key)
    {
        if (!_sprites.TryGetValue(key, out string? relativePath))
        {
            AppLog.Info("未知动作：" + key);
            return;
        }

        try
        {
            if (!_spriteCache.TryGetValue(key, out BitmapSource? bitmap))
            {
                string path = Path.Combine(AssetDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
                bitmap = BitmapFrame.Create(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.OnLoad);
                bitmap.Freeze();
                _spriteCache[key] = bitmap;
            }

            PetImage.Source = bitmap;
        }
        catch (Exception ex)
        {
            AppLog.Error("加载动作失败：" + key, ex);
        }
    }

    private void ResetIdleIntervals()
    {
        if (_isSleepy)
        {
            _blinkIntervalMs = Rand(3500.0, 9000.0);
            _autoActionIntervalMs = Rand(40000.0, 90000.0);
        }
        else
        {
            _blinkIntervalMs = Rand(2000.0, 5500.0);
            _autoActionIntervalMs = Rand(18000.0, 50000.0);
        }
    }

    private void GoIdle()
    {
        _state = PetState.Idle;
        _isBlinking = false;
        _blinkElapsedMs = 0.0;
        _blinkTimerMs = 0.0;
        _autoActionTimerMs = 0.0;
        ResetIdleIntervals();
        _floatTime = 0.0;
        _reactTimerMs = 0.0;
        _extraTimerMs = 0.0;
        _landTimerMs = 0.0;
        _streakTimerMs = 0.0;
        _streakSpriteIndex = -1;
        _reactType = string.Empty;
        _extraType = string.Empty;
        ResetTransform();
        SetSprite("idle_open");
    }

    private void RestoreJumpBaselineIfNeeded()
    {
        if (_state == PetState.Reacting && _reactType == "jump")
        {
            MoveWindowTo(_winX, _reactBaseY, force: true);
        }
    }

    private void React(string[]? types = null)
    {
        if (_state == PetState.Dragging || _state == PetState.Falling)
        {
            return;
        }

        RestoreJumpBaselineIfNeeded();
        _state = PetState.Reacting;
        _reactTimerMs = 0.0;
        _reactType = Pick(types ?? ReactionTypes);
        _reactBaseY = _winY;
        SetSprite(_reactType);
        ResetTransform();
    }

    private void StartStreak()
    {
        if (_state == PetState.Dragging || _state == PetState.Falling)
        {
            return;
        }

        RestoreJumpBaselineIfNeeded();
        _state = PetState.Streak;
        _streakTimerMs = 0.0;
        _streakSpriteIndex = -1;
        ResetTransform();
        ApplyStreakFrame(0.0);
    }

    private void ApplyStreakFrame(double elapsedMs)
    {
        int segment;
        if (elapsedMs < StreakStepMs)
        {
            segment = 0;
        }
        else if (elapsedMs < StreakStepMs + StreakGapMs)
        {
            segment = 1;
        }
        else if (elapsedMs < StreakStepMs * 2 + StreakGapMs)
        {
            segment = 2;
        }
        else if (elapsedMs < StreakStepMs * 2 + StreakGapMs * 2)
        {
            segment = 3;
        }
        else
        {
            segment = 4;
        }

        int spriteIndex = segment / 2;
        if (_streakSpriteIndex != spriteIndex)
        {
            _streakSpriteIndex = spriteIndex;
            SetSprite(StreakTypes[spriteIndex]);
        }

        SpriteTranslate.Y = segment % 2 == 0 ? -12.0 : 0.0;
    }

    private void StartExtra(string type)
    {
        if (_state == PetState.Dragging || _state == PetState.Falling)
        {
            return;
        }

        RestoreJumpBaselineIfNeeded();
        _state = PetState.Extra;
        _extraTimerMs = 0.0;
        _extraType = type;
        SetSprite(type);
        ResetTransform();
    }

    private void StartDrag()
    {
        _state = PetState.Dragging;
        _reactType = string.Empty;
        _extraType = string.Empty;
        _streakSpriteIndex = -1;
        SetSprite("panic");
        ResetTransform();
    }

    private void StartFall()
    {
        if (_pinned)
        {
            GoIdle();
            PersistSettings();
            return;
        }

        NativeMethods.RECT rect = ReadWindowRectPixels();
        NativeMethods.RECT work = GetWorkAreaForPoint(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        double scale = DpiScale;
        _groundY = Math.Max(work.Top, work.Bottom - rect.Height - 40.0 * scale);
        _state = PetState.Falling;
        _velocityY = 0.0;
    }

    private void StartLand()
    {
        _state = PetState.Landing;
        _landTimerMs = 0.0;
        SetSprite("land");
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pointerDown = true;
        _isDragging = false;
        NativeMethods.POINT point = GetCursorPoint(e);
        _pointerDownCursorX = point.X;
        _pointerDownCursorY = point.Y;
        _dragCursorX = point.X;
        _dragCursorY = point.Y;
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pointerDown)
        {
            return;
        }

        NativeMethods.POINT point = GetCursorPoint(e);
        long dxFromDown = point.X - _pointerDownCursorX;
        long dyFromDown = point.Y - _pointerDownCursorY;
        double threshold = DragThresholdDip * DpiScale;
        if (!_isDragging && (Math.Abs(dxFromDown) > threshold || Math.Abs(dyFromDown) > threshold))
        {
            _isDragging = true;
            StartDrag();
            _dragCursorX = point.X;
            _dragCursorY = point.Y;
        }

        if (_isDragging)
        {
            long dx = point.X - _dragCursorX;
            long dy = point.Y - _dragCursorY;
            if (dx != 0 || dy != 0)
            {
                MoveWindowBy(dx, dy);
                _dragCursorX = point.X;
                _dragCursorY = point.Y;
            }
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerDown)
        {
            return;
        }

        _pointerDown = false;
        ReleaseMouseCapture();
        RecordInteraction();
        if (_isDragging)
        {
            _isDragging = false;
            StartFall();
            return;
        }

        RecordClick();
        if (_clickTimes.Count >= StreakCount)
        {
            _clickTimes.Clear();
            StartStreak();
        }
        else
        {
            React();
        }
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        RecordInteraction();
        ShowContextMenu();
    }

    private void ShowContextMenu()
    {
        ContextMenu menu = new();
        menu.Items.Add(MakeMenuItem("🙋 挥手", () => StartExtra("wave")));
        menu.Items.Add(MakeMenuItem("🤔 思考", () => StartExtra("think")));
        menu.Items.Add(MakeMenuItem("💃 跳舞", () => StartExtra("dance")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("🔎 放大", () => ChangeSize(1)));
        menu.Items.Add(MakeMenuItem("🔍 缩小", () => ChangeSize(-1)));
        menu.Items.Add(MakeMenuItem("↺ 还原大小", () =>
        {
            _sizeIndex = DefaultSizeIndex;
            ApplySize(Sizes[_sizeIndex]);
            GoIdle();
            PersistSettings();
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(_pinned ? "📌 释放位置" : "📌 固定在此", () =>
        {
            _pinned = !_pinned;
            PersistSettings();
        }));

        string autoStartHeader;
        switch (AutoStartManager.GetState())
        {
            case AutoStartState.CurrentVersion:
                autoStartHeader = "🚀 开机自启  ✓";
                break;
            case AutoStartState.OtherProgram:
                autoStartHeader = "🚀 开机自启（改用本版）";
                break;
            default:
                autoStartHeader = "🚀 开机自启";
                break;
        }

        menu.Items.Add(MakeMenuItem(autoStartHeader, () =>
        {
            try
            {
                AutoStartManager.Toggle();
            }
            catch (Exception ex)
            {
                AppLog.Error("设置开机自启失败", ex);
                MessageBox.Show(
                    "设置开机自启失败：\n" + ex.Message,
                    "宵宫桌宠",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }));
        menu.Items.Add(MakeMenuItem("🔽 收到托盘", MinimizeToTray));
        menu.Items.Add(MakeMenuItem("❌ 退出", ExitApplication));
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ChangeSize(int delta)
    {
        int next = _sizeIndex + delta;
        if (next < 0 || next >= Sizes.Length)
        {
            return;
        }

        RestoreJumpBaselineIfNeeded();
        _sizeIndex = next;
        ApplySize(Sizes[_sizeIndex]);
        SetSprite(delta > 0 ? "big_happy" : "small_sad");
        _state = PetState.Reacting;
        _reactTimerMs = 0.0;
        _reactType = delta > 0 ? "size_up" : "size_down";
        ResetTransform();
        PersistSettings();
    }

    private void ApplySize(int size)
    {
        Width = size;
        Height = size;
        UpdateLayout();
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.RECT rect = ReadWindowRectPixels();
            _winX = rect.Left;
            _winY = rect.Top;
            MoveWindowTo(_winX, _winY, force: true);
        }
    }

    private static MenuItem MakeMenuItem(string header, Action action)
    {
        MenuItem item = new()
        {
            Header = header
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(ClampCurrentWindow), DispatcherPriority.Loaded);
    }

    private void ClampCurrentWindow()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.RECT rect = ReadWindowRectPixels();
        _winX = rect.Left;
        _winY = rect.Top;
        MoveWindowTo(_winX, _winY, force: true);
    }

    private bool TryGetPrimaryWorkArea(out NativeMethods.RECT work)
    {
        IntPtr monitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = 0, Y = 0 },
            NativeMethods.MonitorDefaultToPrimary);
        return TryGetWorkArea(monitor, out work);
    }

    private static bool TryGetWorkArea(IntPtr monitor, out NativeMethods.RECT work)
    {
        NativeMethods.MONITORINFO info = new()
        {
            Size = Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            work = info.Work;
            return true;
        }

        work = default;
        return false;
    }

    private static NativeMethods.RECT GetWorkAreaForPoint(int x, int y)
    {
        IntPtr monitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = x, Y = y },
            NativeMethods.MonitorDefaultToNearest);
        if (TryGetWorkArea(monitor, out NativeMethods.RECT work))
        {
            return work;
        }

        return new NativeMethods.RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(1, (int)Math.Round(SystemParameters.WorkArea.Right)),
            Bottom = Math.Max(1, (int)Math.Round(SystemParameters.WorkArea.Bottom))
        };
    }

    private NativeMethods.RECT ReadWindowRectPixels()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect))
        {
            return rect;
        }

        double scale = DpiScale;
        int width = (int)Math.Round(Width * scale);
        int height = (int)Math.Round(Height * scale);
        return new NativeMethods.RECT
        {
            Left = (int)Math.Round(_winX),
            Top = (int)Math.Round(_winY),
            Right = (int)Math.Round(_winX) + width,
            Bottom = (int)Math.Round(_winY) + height
        };
    }

    private void MoveWindowBy(double dx, double dy)
    {
        MoveWindowTo(_winX + dx, _winY + dy);
    }

    private void MoveWindowTo(double x, double y, bool force = false)
    {
        if (_hwnd == IntPtr.Zero)
        {
            _winX = x;
            _winY = y;
            return;
        }

        NativeMethods.RECT rect = ReadWindowRectPixels();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        int centerX = (int)Math.Round(x + rect.Width / 2.0);
        int centerY = (int)Math.Round(y + rect.Height / 2.0);
        NativeMethods.RECT work = GetWorkAreaForPoint(centerX, centerY);
        double scale = DpiScale;
        double marginX = 80.0 * scale;
        double marginY = 40.0 * scale;
        double minX = work.Left - rect.Width + marginX;
        double maxX = work.Right - marginX;
        double minY = work.Top;
        double maxY = work.Bottom - marginY;
        if (maxX < minX)
        {
            double midX = (minX + maxX) / 2.0;
            minX = midX;
            maxX = midX;
        }

        if (maxY < minY)
        {
            double midY = (minY + maxY) / 2.0;
            minY = midY;
            maxY = midY;
        }

        int nextX = (int)Math.Round(Math.Clamp(x, minX, maxX));
        int nextY = (int)Math.Round(Math.Clamp(y, minY, maxY));
        if (!force && nextX == (int)_winX && nextY == (int)_winY)
        {
            return;
        }

        if (!NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                nextX,
                nextY,
                0,
                0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
        {
            AppLog.Error("移动窗口失败", new Win32Exception(Marshal.GetLastWin32Error()));
            return;
        }

        _winX = nextX;
        _winY = nextY;
    }

    private static NativeMethods.POINT GetCursorPoint(MouseEventArgs e)
    {
        if (NativeMethods.GetCursorPos(out NativeMethods.POINT point))
        {
            return point;
        }

        if (Application.Current?.MainWindow is Window window)
        {
            Point fallback = window.PointToScreen(e.GetPosition(window));
            return new NativeMethods.POINT
            {
                X = (int)Math.Round(fallback.X),
                Y = (int)Math.Round(fallback.Y)
            };
        }

        return default;
    }

    private void RecordInteraction()
    {
        _lastInteractionTimestamp = Stopwatch.GetTimestamp();
        if (!_isSleepy)
        {
            return;
        }

        _isSleepy = false;
        _blinkTimerMs = 0.0;
        _blinkElapsedMs = 0.0;
        _autoActionTimerMs = 0.0;
        _autoActionIntervalMs = Rand(18000.0, 50000.0);
        _blinkIntervalMs = Rand(2000.0, 5500.0);
        _isBlinking = false;
        if (_state == PetState.Idle)
        {
            SetSprite("idle_open");
        }
    }

    private void RecordClick()
    {
        long now = Environment.TickCount64;
        _clickTimes.Enqueue(now);
        while (_clickTimes.Count > 0 && now - _clickTimes.Peek() > (long)StreakWindowMs)
        {
            _clickTimes.Dequeue();
        }
    }

    private void GameLoop(object? sender, EventArgs e)
    {
        try
        {
            long now = Stopwatch.GetTimestamp();
            double dt = (now - _lastFrameTimestamp) / (double)Stopwatch.Frequency;
            _lastFrameTimestamp = now;
            dt = Math.Min(dt, 0.1);

            switch (_state)
            {
                case PetState.Idle:
                    UpdateIdle(dt);
                    break;
                case PetState.Reacting:
                    UpdateReacting(dt);
                    break;
                case PetState.Streak:
                    UpdateStreak(dt);
                    break;
                case PetState.Falling:
                    UpdateFalling(dt);
                    break;
                case PetState.Landing:
                    UpdateLanding(dt);
                    break;
                case PetState.Extra:
                    UpdateExtra(dt);
                    break;
            }

            if (_state == PetState.Idle)
            {
                if (!_pinned && !_isSleepy)
                {
                    _floatTime += dt;
                    SpriteTranslate.Y = Math.Sin(_floatTime * FloatSpeed) * FloatAmp;
                }
                else if (SpriteTranslate.Y != 0.0)
                {
                    SpriteTranslate.Y = 0.0;
                }
            }
        }
        catch (Exception ex)
        {
            long now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(_lastLoopErrorTimestamp, now).TotalSeconds > 10.0)
            {
                _lastLoopErrorTimestamp = now;
                AppLog.Error("动画循环异常", ex);
            }
        }
    }

    private void UpdateIdle(double dt)
    {
        double elapsedMs = dt * 1000.0;
        if (!_isSleepy && Stopwatch.GetElapsedTime(_lastInteractionTimestamp).TotalMilliseconds > SleepyThresholdMs)
        {
            _isSleepy = true;
            _isBlinking = false;
            _blinkTimerMs = 0.0;
            _blinkElapsedMs = 0.0;
            _autoActionTimerMs = 0.0;
            _floatTime = 0.0;
            ResetFloatOffset();
            ResetIdleIntervals();
            SetSprite("idle_open");
        }

        double blinkDuration = _isSleepy ? 600.0 : 180.0;
        if (_isBlinking)
        {
            _blinkElapsedMs += elapsedMs;
            if (_blinkElapsedMs >= blinkDuration)
            {
                _isBlinking = false;
                SetSprite("idle_open");
                _blinkIntervalMs = _isSleepy ? Rand(3500.0, 9000.0) : Rand(2000.0, 5500.0);
                _blinkTimerMs = 0.0;
            }
        }
        else
        {
            _blinkTimerMs += elapsedMs;
            if (_blinkTimerMs >= _blinkIntervalMs)
            {
                _isBlinking = true;
                _blinkElapsedMs = 0.0;
                SetSprite("idle_blink");
            }
        }

        _autoActionTimerMs += elapsedMs;
        if (_autoActionTimerMs >= _autoActionIntervalMs)
        {
            _autoActionIntervalMs = _isSleepy ? Rand(40000.0, 90000.0) : Rand(18000.0, 50000.0);
            StartExtra(Pick(ExtraTypes));
        }
    }

    private void ResetFloatOffset()
    {
        SpriteTranslate.Y = 0.0;
    }

    private void UpdateStreak(double dt)
    {
        _streakTimerMs += dt * 1000.0;
        if (_streakTimerMs >= StreakTotalMs)
        {
            GoIdle();
            return;
        }

        ApplyStreakFrame(_streakTimerMs);
    }

    private void UpdateReacting(double dt)
    {
        _reactTimerMs += dt * 1000.0;
        double progress = Math.Clamp(_reactTimerMs / ReactionDurMs, 0.0, 1.0);
        switch (_reactType)
        {
            case "jump":
            {
                double offset = 55.0 * DpiScale * Math.Sin(progress * Math.PI);
                MoveWindowTo(_winX, Math.Round(_reactBaseY - offset));
                break;
            }
            case "shy":
            {
                SpriteRotate.Angle = 8.0 * Math.Sin(progress * Math.PI * 4.0) * (1.0 - progress);
                break;
            }
            case "laugh":
            {
                SpriteTranslate.Y = -6.0 * Math.Abs(Math.Sin(progress * Math.PI * 3.0));
                break;
            }
            case "size_up":
            case "size_down":
            {
                if (_reactTimerMs >= SizeReactDurMs)
                {
                    GoIdle();
                    return;
                }

                double seconds = _reactTimerMs / 1000.0;
                double direction = _reactType == "size_up" ? 1.0 : -1.0;
                double scale = 1.0 + 0.06 * Math.Sin(seconds * Math.PI * 2.0) * direction;
                SpriteScale.ScaleX = scale;
                SpriteScale.ScaleY = scale;
                break;
            }
        }

        if (_reactTimerMs >= ReactionDurMs)
        {
            if (_reactType == "jump")
            {
                MoveWindowTo(_winX, Math.Round(_reactBaseY));
            }

            GoIdle();
        }
    }

    private void UpdateFalling(double dt)
    {
        double scale = DpiScale;
        _velocityY += Gravity * scale * dt;
        double nextY = _winY + _velocityY * dt;
        if (nextY >= _groundY)
        {
            MoveWindowTo(_winX, _groundY);
            if (Math.Abs(_velocityY) > MinBounceVel * scale)
            {
                _velocityY *= -BounceFactor;
            }
            else
            {
                _velocityY = 0.0;
                StartLand();
            }
        }
        else
        {
            MoveWindowTo(_winX, nextY);
        }
    }

    private void UpdateLanding(double dt)
    {
        _landTimerMs += dt * 1000.0;
        if (_landTimerMs >= LandDurMs)
        {
            GoIdle();
            PersistSettings();
        }
    }

    private void UpdateExtra(double dt)
    {
        _extraTimerMs += dt * 1000.0;
        double progress = _extraTimerMs / ExtraDurMs;
        switch (_extraType)
        {
            case "dance":
            {
                SpriteTranslate.Y = -10.0 * Math.Abs(Math.Sin(progress * Math.PI * 4.0));
                SpriteRotate.Angle = 5.0 * Math.Sin(progress * Math.PI * 3.0);
                break;
            }
            case "wave":
                SpriteRotate.Angle = 6.0 * Math.Sin(progress * Math.PI * 2.5);
                break;
            case "think":
                SpriteRotate.Angle = 3.0 * Math.Sin(progress * Math.PI * 1.5);
                break;
        }

        if (_extraTimerMs >= ExtraDurMs)
        {
            GoIdle();
        }
    }

    private void CreateTrayIcon()
    {
        try
        {
            string iconPath = Path.Combine(AssetDirectory, "app.ico");
            DrawingIcon? icon = File.Exists(iconPath) ? new DrawingIcon(iconPath) : null;
            if (icon is null && Environment.ProcessPath is string executable)
            {
                icon = DrawingIcon.ExtractAssociatedIcon(executable);
            }

            if (icon is null)
            {
                AppLog.Info("未找到托盘图标资源，继续运行。");
                return;
            }

            _trayIconImage = icon;
            Forms.ContextMenuStrip menu = new();
            Forms.ToolStripMenuItem showItem = new("显示宵宫");
            showItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
            Forms.ToolStripMenuItem exitItem = new("退出");
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication));
            menu.Items.Add(showItem);
            menu.Items.Add(exitItem);
            _trayMenu = menu;

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon,
                Text = "宵宫桌宠 — 双击显示 / 右键菜单",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
        }
        catch (Exception ex)
        {
            AppLog.Error("创建托盘图标失败", ex);
        }
    }

    internal void RestoreFromTray()
    {
        if (_isExiting)
        {
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        RecordInteraction();
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        if (!_timer.IsEnabled)
        {
            _lastFrameTimestamp = Stopwatch.GetTimestamp();
            _timer.Start();
        }
    }

    private void MinimizeToTray()
    {
        if (_trayIcon is null)
        {
            return;
        }

        _timer.Stop();
        Hide();
        _trayIcon.Visible = true;
    }

    private void CancelTransientState()
    {
        _pointerDown = false;
        _isDragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        RestoreJumpBaselineIfNeeded();
        GoIdle();
    }

    private void PersistSettings()
    {
        _settings.SizeIndex = _sizeIndex;
        _settings.Pinned = _pinned;
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect))
        {
            _settings.X = rect.Left;
            _settings.Y = rect.Top;
        }

        SettingsStore.Save(_settings);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isExiting || _trayIcon is null)
        {
            _isExiting = true;
            PersistSettings();
            return;
        }

        e.Cancel = true;
        CancelTransientState();
        PersistSettings();
        MinimizeToTray();
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _timer.Stop();
        CancelTransientState();
        PersistSettings();
        DisposeTray();
        Application.Current.Shutdown();
    }

    private void DisposeTray()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayMenu?.Dispose();
        _trayMenu = null;
        _trayIconImage?.Dispose();
        _trayIconImage = null;
    }

    private void OnApplicationExit(object sender, ExitEventArgs e)
    {
        _timer.Stop();
        PersistSettings();
        DisposeTray();
    }
}
