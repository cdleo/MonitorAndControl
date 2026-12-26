using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PopupHost;

internal static class NativeMethods
{
    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    internal struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    internal static readonly IntPtr HWND_TOPMOST = new(-1);
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_SHOWWINDOW = 0x0040;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const int SW_MINIMIZE = 6;
}

/// <summary>
/// A button that never takes the keyboard focus. The popup comes up in front of a game, and a key the
/// child was already pressing (Space, Enter) must not send a request they did not mean to send.
/// </summary>
internal sealed class MouseOnlyButton : Button
{
    public MouseOnlyButton()
    {
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override bool ShowFocusCues => false;
}

public class WarningPopup : Form
{
    /// <summary>PopupHost's exit code when the child pressed "Ask for more time" (DeviceMon records the request).</summary>
    public const int AskedForMoreTimeExitCode = 10;
    // With the button, the window stays up this long after the app is closed, so there is time to press it.
    private const int AskWindowAfterCloseMs = 20000;

    private readonly Label _messageLabel;
    private readonly Label _countdownLabel;
    private readonly Label _detailLabel;
    private readonly Button? _askButton;
    private readonly string _closedTemplate;
    private bool _closingScheduled;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly System.Windows.Forms.Timer _checkTimer;
    private readonly string _processName;
    private readonly string _appName;
    private readonly string _closingTemplate;
    private readonly string _closingNowText;
    private int _secondsRemaining;

    public WarningPopup(
        string appName,
        int totalSeconds,
        string message,
        string processName,
        string reason = "",
        string detail = "",
        string closingTemplate = "Closing {app} in {seconds} seconds...",
        string closedTemplate = "{app} was closed.",
        string closingNowText = "Closing...",
        string askText = "")
    {
        _secondsRemaining = totalSeconds;
        _processName = processName;
        _appName = appName;
        _closingTemplate = closingTemplate;
        _closedTemplate = closedTemplate;
        _closingNowText = closingNowText;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(30, 30, 46);
        Opacity = 0.95;

        _messageLabel = NewLabel(
            string.IsNullOrWhiteSpace(reason) ? message : reason,
            Color.FromArgb(255, 200, 100), new Font("Segoe UI", 16, FontStyle.Bold));

        _countdownLabel = NewLabel(
            totalSeconds > 0 ? FormatCountdown(totalSeconds) : FormatTemplate(closedTemplate, 0),
            Color.White, new Font("Segoe UI", 20, FontStyle.Bold));

        _detailLabel = NewLabel(
            string.IsNullOrWhiteSpace(detail) ? message : detail,
            Color.FromArgb(190, 190, 205), new Font("Segoe UI", 10, FontStyle.Regular));

        Controls.AddRange(new Control[] { _messageLabel, _countdownLabel, _detailLabel });

        if (!string.IsNullOrWhiteSpace(askText))
        {
            _askButton = new MouseOnlyButton
            {
                Text = askText,
                UseMnemonic = false,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 200, 100),
                ForeColor = Color.FromArgb(30, 30, 46),
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                Cursor = Cursors.Hand,
                AutoSize = false
            };
            _askButton.FlatAppearance.BorderSize = 0;
            _askButton.Click += (_, _) =>
            {
                AskedForMoreTime = true;
                Close();
            };
            Controls.Add(_askButton);
        }

        // The countdown text changes every second; size its line for the longest text it will show.
        LayOutLabels(totalSeconds > 0
            ? new[] { FormatCountdown(totalSeconds), _closingNowText, FormatTemplate(_closedTemplate, 0) }
            : new[] { _countdownLabel.Text });

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };

        _checkTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _checkTimer.Tick += (s, e) =>
        {
            if (!string.IsNullOrEmpty(_processName) && !IsProcessRunning(_processName))
            {
                _checkTimer.Stop();
                _timer.Stop();
                AppClosed();
            }
        };
        _checkTimer.Start();
        _timer.Tick += (s, e) =>
        {
            _secondsRemaining--;
            if (_secondsRemaining <= 0)
            {
                _timer.Stop();
                _countdownLabel.Text = _closingNowText;
                CloseAfter(_askButton != null ? AskWindowAfterCloseMs : 2000);
            }
            else
            {
                _countdownLabel.Text = FormatCountdown(_secondsRemaining);
            }
        };
        if (totalSeconds > 0)
        {
            _timer.Start();
        }
        else
        {
            CloseAfter(_askButton != null ? AskWindowAfterCloseMs : 7000);
        }
    }

    /// <summary>True once the child pressed "Ask for more time".</summary>
    public bool AskedForMoreTime { get; private set; }

    /// <summary>The "Ask for more time" button, when DeviceMon asked for one.</summary>
    public Button? AskButton => _askButton;

    // The app is gone. Without the button there is nothing left to do here; with it, say the app was
    // closed and leave the button up for a while.
    private void AppClosed()
    {
        if (_askButton == null)
        {
            Close();
            return;
        }
        _countdownLabel.Text = FormatTemplate(_closedTemplate, 0);
        CloseAfter(AskWindowAfterCloseMs);
    }

    private void CloseAfter(int milliseconds)
    {
        if (_closingScheduled) return;
        _closingScheduled = true;
        var closeTimer = new System.Windows.Forms.Timer { Interval = milliseconds };
        closeTimer.Tick += (_, __) => { closeTimer.Stop(); Close(); };
        closeTimer.Start();
    }

    private static Label NewLabel(string text, Color color, Font font) => new()
    {
        Text = text,
        ForeColor = color,
        Font = font,
        AutoSize = false,
        UseMnemonic = false, // an & in an app name is shown, not turned into an underline
        TextAlign = ContentAlignment.MiddleCenter
    };

    /// <summary>
    /// Stacks the three lines and sizes the window to fit them. Each line is measured with its real
    /// font, which Windows enlarges at 125 % or 150 % display scaling, so long or translated text
    /// wraps onto more lines instead of being cut off. (The old fixed 420 x 170 window cut the
    /// countdown's second line, and its docking order hid the detail line completely.)
    /// </summary>
    private void LayOutLabels(IEnumerable<string> countdownTexts)
    {
        int padding = LogicalToDeviceUnits(20);
        int gap = LogicalToDeviceUnits(8);
        int width = LogicalToDeviceUnits(460);
        int textWidth = width - 2 * padding;

        int HeightFor(Label label, string text)
        {
            string original = label.Text;
            label.Text = text;
            int height = label.GetPreferredSize(new Size(textWidth, 0)).Height;
            label.Text = original;
            return height;
        }

        int y = padding;
        void Place(Label label, int height)
        {
            label.SetBounds(padding, y, textWidth, height);
            y += height + gap;
        }

        Place(_messageLabel, HeightFor(_messageLabel, _messageLabel.Text));
        Place(_countdownLabel, countdownTexts.Max(text => HeightFor(_countdownLabel, text)));
        Place(_detailLabel, HeightFor(_detailLabel, _detailLabel.Text));

        if (_askButton != null)
        {
            // Centred under the text, wide enough for the label in any language.
            var text = TextRenderer.MeasureText(_askButton.Text, _askButton.Font);
            int buttonWidth = Math.Min(textWidth, Math.Max(LogicalToDeviceUnits(200), text.Width + LogicalToDeviceUnits(40)));
            int buttonHeight = Math.Max(LogicalToDeviceUnits(36), text.Height + LogicalToDeviceUnits(16));
            y += LogicalToDeviceUnits(4);
            _askButton.SetBounds(padding + (textWidth - buttonWidth) / 2, y, buttonWidth, buttonHeight);
            y += buttonHeight + gap;
        }

        ClientSize = new Size(width, y - gap + padding);
    }

    private static bool IsProcessRunning(string processName)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(processName));
        try { return processes.Length > 0; }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private string FormatCountdown(int seconds) => FormatTemplate(_closingTemplate, seconds);

    private string FormatTemplate(string template, int seconds) =>
        template
            .Replace("{app}", _appName)
            .Replace("{seconds}", seconds.ToString());

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Minimize the foreground window only if it's fullscreen
        var fg = NativeMethods.GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != Handle)
        {
            if (NativeMethods.GetWindowRect(fg, out var rect))
            {
                var screenW = Screen.PrimaryScreen?.Bounds.Width ?? 0;
                var screenH = Screen.PrimaryScreen?.Bounds.Height ?? 0;
                var w = rect.Right - rect.Left;
                var h = rect.Bottom - rect.Top;
                if (w >= screenW && h >= screenH)
                    NativeMethods.ShowWindow(fg, NativeMethods.SW_MINIMIZE);
            }
        }

        var screen = Screen.PrimaryScreen?.WorkingArea;
        if (screen.HasValue)
        {
            // Bottom centre of the working area (it does not start at 0,0 when the taskbar is on the top or left).
            Left = screen.Value.Left + (screen.Value.Width - Width) / 2;
            Top = Math.Max(screen.Value.Top, screen.Value.Bottom - Height - LogicalToDeviceUnits(60));
        }
        TopMost = true;
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        BringToFront();
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _checkTimer.Stop();
        _timer.Stop();
        base.OnFormClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
            Close();
        base.OnKeyDown(e);
    }

    protected override void OnClick(EventArgs e)
    {
        Close();
        base.OnClick(e);
    }
}
