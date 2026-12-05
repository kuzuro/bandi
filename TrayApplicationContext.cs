using System.Diagnostics;
using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Bandi;

/// <summary>
/// 시스템 트레이 상주, 메뉴/단축키 제어 및 오버레이/훅 생명주기 관리
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _activeIcon;
    private readonly Icon _inactiveIcon;
    private readonly OverlayForm _overlayForm;
    private readonly MouseHook _mouseHook;
    private readonly HotkeyManager _hotkeyManager;
    private readonly System.Windows.Forms.Timer _singleClickTimer;
    private readonly ToolStripMenuItem _toggleHighlightItem;
    private readonly ToolStripMenuItem _startupItem;
    private SettingsForm? _settingsForm;
    private bool _hotkeyFailureNotified;
    private bool _cleanedUp;

    public TrayApplicationContext()
    {
        _settings = AppSettings.Load();

        ApplyCursorSizeOnStartup();

        // 커서 색상도 전역 마우스 훅을 켜기 전에 적용 (커서 다시 불러오기에 시간이 걸릴 수 있음)
        if (CursorColorManager.IsTint(_settings.GetCursorColor()))
        {
            CursorColorManager.Apply(_settings.GetCursorColor(), _settings.CursorBaseSize);
        }
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // schtasks 조회는 수백 ms가 걸릴 수 있으므로 전역 마우스 훅을 켜기 전에 끝낸다.
        // (훅이 켜진 상태에서 UI 스레드가 막히면 시스템 전체 마우스가 끊기고, 오래 걸리면 Windows가 훅을 제거한다)
        bool startupEnabled = StartupManager.IsEnabled();

        _overlayForm = new OverlayForm(_settings);

        _mouseHook = new MouseHook();
        _mouseHook.MouseMoved += pt => _overlayForm.UpdateCursorPosition(pt);
        _mouseHook.MouseClicked += (pt, btn) => _overlayForm.TriggerClick(pt, btn);

        _hotkeyManager = new HotkeyManager();
        _hotkeyManager.ToggleHighlightPressed += () => OnToggleHighlight(null, EventArgs.Empty);

        _activeIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty)
            ?? CreateTrayIcon(active: true);
        _inactiveIcon = CreateTrayIcon(active: false);

        _toggleHighlightItem = new ToolStripMenuItem("강조 효과 켜기 (Ctrl+Shift+H)", null, OnToggleHighlight)
        {
            Checked = _settings.HighlightEnabled
        };

        _startupItem = new ToolStripMenuItem("윈도우 시작 시 자동 실행", null, OnToggleStartup)
        {
            Checked = startupEnabled
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_toggleHighlightItem);
        menu.Items.Add(new ToolStripMenuItem("설정...", null, OnOpenSettings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("종료", null, OnExit));

        _trayIcon = new NotifyIcon
        {
            Icon = _activeIcon,
            Text = "bandi - 마우스 강조기",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseClick += OnTrayMouseClick;
        _trayIcon.MouseDoubleClick += OnTrayMouseDoubleClick;

        _singleClickTimer = new System.Windows.Forms.Timer { Interval = SystemInformation.DoubleClickTime };
        _singleClickTimer.Tick += (_, _) =>
        {
            _singleClickTimer.Stop();
            OnToggleHighlight(null, EventArgs.Empty);
        };

        SyncState();

        // 모든 초기화가 끝난 뒤 마지막에 전역 마우스 훅 시작.
        // 실패해도 강조 원은 렌더 타이머가 커서 위치를 직접 읽어 동작하지만 클릭 표시는 불가하므로 안내
        if (!_mouseHook.Start())
        {
            _trayIcon.ShowBalloonTip(
                5000,
                "bandi",
                "마우스 감지를 시작하지 못해 클릭 표시가 동작하지 않습니다. bandi를 다시 실행해 주세요.",
                ToolTipIcon.Warning);
        }
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            // 더블클릭의 첫 클릭일 수 있으므로 더블클릭 판정 시간이 지난 뒤에 토글
            _singleClickTimer.Stop();
            _singleClickTimer.Start();
        }
        else if (e.Button == MouseButtons.Middle)
        {
            OnOpenSettings(sender, EventArgs.Empty);
        }
    }

    private void OnTrayMouseDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;

        // 첫 클릭으로 예약된 강조 토글을 취소하고 설정 창 열기
        _singleClickTimer.Stop();
        OnOpenSettings(sender, EventArgs.Empty);
    }

    private void OnToggleHighlight(object? sender, EventArgs e)
    {
        _settings.HighlightEnabled = !_settings.HighlightEnabled;
        _settings.Save();
        SyncState();
    }

    private void SyncState()
    {
        _toggleHighlightItem.Checked = _settings.HighlightEnabled;
        if (!_hotkeyManager.SetEnabled(_settings.HotkeysEnabled) && !_hotkeyFailureNotified)
        {
            // 다른 프로그램이 같은 단축키를 이미 사용 중인 경우 한 번만 안내
            _hotkeyFailureNotified = true;
            _trayIcon.ShowBalloonTip(
                5000,
                "bandi",
                "Ctrl+Shift+H 단축키를 다른 프로그램이 사용 중이라 등록하지 못했습니다. 트레이 아이콘 클릭으로 켜고 끌 수 있습니다.",
                ToolTipIcon.Warning);
        }

        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.SyncFromSettings();
        }

        if (_settings.HighlightEnabled)
        {
            _overlayForm.StartOverlay();
            _overlayForm.RequestRedraw();
            _trayIcon.Icon = _activeIcon;
            _trayIcon.Text = "bandi - 마우스 강조기 (켜짐)";
        }
        else
        {
            _overlayForm.StopOverlay();
            _trayIcon.Icon = _inactiveIcon;
            _trayIcon.Text = "bandi - 마우스 강조기 (꺼짐)";
        }
    }

    private void OnOpenSettings(object? sender, EventArgs e)
    {
        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            _settings,
            SyncState,
            rect => _overlayForm.SuppressedScreenRect = rect,
            _activeIcon,
            RestartFrom,
            () => _startupItem.Checked,
            SetStartupEnabled);
        _settingsForm.FormClosed += (_, _) =>
        {
            _overlayForm.SuppressedScreenRect = null;
            _settingsForm = null;
        };
        _settingsForm.Show();
    }

    private void OnToggleStartup(object? sender, EventArgs e) => SetStartupEnabled(!_startupItem.Checked);

    /// <summary>
    /// 자동 실행 등록/해제. 트레이 메뉴와 설정 창이 함께 쓰며, 끝나면 양쪽 표시를 실제 상태로 맞춘다.
    /// </summary>
    private async void SetStartupEnabled(bool targetState)
    {
        // 이미 변경 중이면 무시. 진행 중인 변경이 끝날 때 설정 창도 실제 상태로 맞춰진다
        if (!_startupItem.Enabled) return;

        // 마우스 훅이 동작 중인 UI 스레드를 막지 않도록 백그라운드에서 실행
        _startupItem.Enabled = false;
        (bool ok, string? error) = await Task.Run(() =>
        {
            bool result = StartupManager.SetEnabled(targetState, out string? message);
            return (result, message);
        });

        if (_cleanedUp) return;
        _startupItem.Enabled = true;

        if (ok)
        {
            _startupItem.Checked = targetState;
        }

        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.SetStartupState(_startupItem.Checked);
        }

        if (!ok)
        {
            MessageBox.Show(
                $"자동 실행 설정 변경에 실패했습니다.\n{error}",
                "bandi",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// 설치 후 새 경로의 실행 파일로 재시작한다.
    /// 현재 프로세스를 먼저 정리(커서 복원, 설정 저장)해야 새 프로세스가 원래 커서 크기를 올바르게 기억한다.
    /// </summary>
    private void RestartFrom(string exePath)
    {
        Cleanup();
        Program.ReleaseMutexForRestart();

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"설치된 bandi를 실행하지 못했습니다. 직접 실행해 주세요.\n{exePath}\n\n{ex.Message}",
                "bandi",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        ExitThread();
    }

    /// <summary>
    /// 화면 배율이나 해상도가 바뀌면 커서 픽셀 크기가 달라지므로 색칠한 커서를 다시 만든다.
    /// </summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_cleanedUp) return;

        Color color = _settings.GetCursorColor();
        int size = _settings.CursorBaseSize;
        if (!CursorColorManager.IsTint(color)) return;

        Task.Run(() => CursorColorManager.Apply(color, size));
    }

    private void OnExit(object? sender, EventArgs e)
    {
        Cleanup();
        ExitThread();
        Application.Exit();
    }

    /// <summary>
    /// 원래 커서 크기를 기억해 두고, 설정된 크기와 다를 때만 시스템 커서 크기를 변경한다.
    /// </summary>
    private void ApplyCursorSizeOnStartup()
    {
        int current = CursorSizeManager.GetCursorSize();

        // 이전 실행이 비정상 종료되어 값이 남아 있으면 그 값을 원래 크기로 유지
        if (_settings.OriginalCursorSize is null)
        {
            _settings.OriginalCursorSize = current;
            _settings.Save();
        }

        if (current != _settings.CursorBaseSize)
        {
            CursorSizeManager.SetCursorSize(_settings.CursorBaseSize);
        }
    }

    /// <summary>
    /// 종료 시 사용자의 원래 커서 크기로 복원한다.
    /// </summary>
    private void RestoreCursorSize()
    {
        if (_settings.OriginalCursorSize is not int original) return;

        if (CursorSizeManager.GetCursorSize() != original)
        {
            CursorSizeManager.SetCursorSize(original);
        }

        _settings.OriginalCursorSize = null;
        _settings.Save();
    }

    /// <summary>
    /// 리소스 해제 및 커서 복원. 종료 메뉴와 Dispose 양쪽에서 호출되므로 한 번만 실행된다.
    /// </summary>
    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        _trayIcon.Visible = false;
        _singleClickTimer.Stop();
        _singleClickTimer.Dispose();
        _hotkeyManager.Dispose();
        _mouseHook.Dispose();
        _overlayForm.StopOverlay();
        _overlayForm.Dispose();
        _settingsForm?.Dispose();
        _trayIcon.Dispose();
        _activeIcon.Dispose();
        _inactiveIcon.Dispose();

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        CursorColorManager.Shutdown();
        RestoreCursorSize();
    }

    private static Icon CreateTrayIcon(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            Color fillColor = active
                ? Color.FromArgb(210, 255, 210, 40)
                : Color.FromArgb(140, 150, 150, 150);
            Color ringColor = active
                ? Color.FromArgb(255, 255, 130, 30)
                : Color.FromArgb(200, 100, 100, 100);

            using var glowBrush = new SolidBrush(fillColor);
            g.FillEllipse(glowBrush, 2, 2, 28, 28);

            using var ringPen = new Pen(ringColor, 2f);
            g.DrawEllipse(ringPen, 3, 3, 26, 26);

            Point[] pointer =
            [
                new Point(11, 8),
                new Point(11, 23),
                new Point(15, 19),
                new Point(19, 25),
                new Point(21, 24),
                new Point(17, 18),
                new Point(22, 18)
            ];
            g.FillPolygon(Brushes.White, pointer);
            g.DrawPolygon(Pens.Black, pointer);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cleanup();
        }
        base.Dispose(disposing);
    }
}
