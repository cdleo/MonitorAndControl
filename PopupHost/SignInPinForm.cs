namespace PopupHost;

/// <summary>Everything the sign-in PIN box shows, in the dashboard's language (the GameHost service sends it).</summary>
public sealed record SignInPinTexts(
    string Title,
    string Heading,
    string Message,
    string PinLabel,
    string TimeLabel,
    string AllowText,
    string CountdownTemplate,
    string TooShortText,
    string CheckingText,
    int Seconds,
    int MinLength,
    IReadOnlyList<(int Minutes, string Text)> Choices,
    int DefaultMinutes);

/// <summary>
/// The box the GameHost service opens on the child's desktop for a minute before it signs the account out at
/// bedtime or when PC time is used up. A parent who is at the PC types the PIN and picks how long; the service
/// checks the PIN (with the same lockout as remote changes) and lets the account stay signed in that long.
///
/// It never takes the keyboard by itself (a game may be in front), and Allow is a mouse-only button, so keys the
/// child happens to be pressing can neither send a guess nor use up the attempts before a lockout.
/// </summary>
public sealed class SignInPinForm : Form
{
    public delegate Task<(bool Ok, string Message)> PinSender(string pin, int minutes);

    private static readonly Color Background = Color.FromArgb(30, 30, 46);
    private static readonly Color Accent = Color.FromArgb(255, 200, 100);
    private static readonly Color ErrorColor = Color.FromArgb(255, 150, 150);
    private static readonly Color SuccessColor = Color.FromArgb(150, 230, 150);

    private readonly SignInPinTexts _texts;
    private readonly PinSender _send;
    private readonly Label _heading;
    private readonly Label _message;
    private readonly Label _pinLabel;
    private readonly TextBox _pin;
    private readonly Label _timeLabel;
    private readonly ComboBox _minutes;
    private readonly Button _allow;
    private readonly Label _status;
    private readonly Label _countdown;
    private readonly System.Windows.Forms.Timer _timer;
    private int _secondsLeft;
    private bool _busy;
    private bool _closingScheduled;

    public SignInPinForm(SignInPinTexts texts, PinSender send)
    {
        _texts = texts;
        _send = send;
        _secondsLeft = Math.Max(1, texts.Seconds);

        Text = texts.Title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Background;
        KeyPreview = false;

        _heading = NewLabel(texts.Heading, Accent, new Font("Segoe UI", 16, FontStyle.Bold));
        _message = NewLabel(texts.Message, Color.FromArgb(210, 210, 222), new Font("Segoe UI", 10.5f, FontStyle.Regular));
        _pinLabel = NewLabel(texts.PinLabel, Color.White, new Font("Segoe UI", 10, FontStyle.Bold), ContentAlignment.MiddleLeft);
        _pin = new TextBox
        {
            UseSystemPasswordChar = true,
            MaxLength = 64,
            Font = new Font("Segoe UI", 12),
            TabIndex = 0
        };
        // Enter does nothing: only a click on Allow sends the PIN.
        _pin.KeyPress += (_, e) => { if (e.KeyChar == '\r') e.Handled = true; };
        _timeLabel = NewLabel(texts.TimeLabel, Color.White, new Font("Segoe UI", 10, FontStyle.Bold), ContentAlignment.MiddleLeft);
        _minutes = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font("Segoe UI", 11),
            TabIndex = 1
        };
        foreach (var choice in texts.Choices) _minutes.Items.Add(choice.Text);
        var preferred = texts.Choices.ToList().FindIndex(c => c.Minutes == texts.DefaultMinutes);
        if (_minutes.Items.Count > 0) _minutes.SelectedIndex = preferred >= 0 ? preferred : 0;

        _allow = new MouseOnlyButton
        {
            Text = texts.AllowText,
            UseMnemonic = false,
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background,
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            Cursor = Cursors.Hand,
            AutoSize = false
        };
        _allow.FlatAppearance.BorderSize = 0;
        _allow.Click += (_, _) => LastSubmit = SubmitAsync();

        _status = NewLabel("", ErrorColor, new Font("Segoe UI", 10, FontStyle.Bold));
        _countdown = NewLabel(Countdown(_secondsLeft), Color.FromArgb(190, 190, 205), new Font("Segoe UI", 10, FontStyle.Regular));

        Controls.AddRange(new Control[] { _heading, _message, _pinLabel, _pin, _timeLabel, _minutes, _allow, _status, _countdown });
        ActiveControl = _pin;
        LayOut();

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) =>
        {
            if (_secondsLeft > 0) _secondsLeft--;
            _countdown.Text = Countdown(_secondsLeft);
            // While the service is checking a PIN the box waits for its answer (the service allows a few seconds more).
            if (_secondsLeft == 0 && !_busy) CloseAfter(0);
        };
        _timer.Start();
    }

    public TextBox PinBox => _pin;
    public ComboBox MinutesBox => _minutes;
    public Button AllowButton => _allow;
    public string StatusText => _status.Text;
    /// <summary>The last press of Allow, so a test can wait for the answer.</summary>
    public Task? LastSubmit { get; private set; }
    /// <summary>True once the service let the account stay signed in.</summary>
    public bool Allowed { get; private set; }

    private string Countdown(int seconds) => _texts.CountdownTemplate.Replace("{seconds}", seconds.ToString());

    private async Task SubmitAsync()
    {
        if (_busy || Allowed) return;
        var pin = _pin.Text;
        if (pin.Length < _texts.MinLength)
        {
            ShowStatus(_texts.TooShortText, ErrorColor);
            return;
        }
        var index = _minutes.SelectedIndex;
        if (index < 0 || index >= _texts.Choices.Count) return;

        _busy = true;
        SetInputEnabled(false);
        ShowStatus(_texts.CheckingText, Color.White);
        var (ok, message) = await _send(pin, _texts.Choices[index].Minutes);
        _pin.Text = "";
        _busy = false;
        if (ok)
        {
            Allowed = true;
            _timer.Stop();
            _countdown.Text = "";
            ShowStatus(message, SuccessColor);
            CloseAfter(4000);
            return;
        }
        ShowStatus(message, ErrorColor);
        if (_secondsLeft == 0) { CloseAfter(3000); return; }
        SetInputEnabled(true);
    }

    private void SetInputEnabled(bool enabled)
    {
        _pin.Enabled = enabled;
        _minutes.Enabled = enabled;
        _allow.Enabled = enabled;
    }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
        LayOut();
    }

    private void CloseAfter(int milliseconds)
    {
        if (_closingScheduled) return;
        _closingScheduled = true;
        if (milliseconds <= 0) { BeginInvoke(Close); return; }
        var closeTimer = new System.Windows.Forms.Timer { Interval = milliseconds };
        closeTimer.Tick += (_, _) => { closeTimer.Stop(); Close(); };
        closeTimer.Start();
    }

    private static Label NewLabel(string text, Color color, Font font, ContentAlignment align = ContentAlignment.MiddleCenter) => new()
    {
        Text = text,
        ForeColor = color,
        Font = font,
        AutoSize = false,
        UseMnemonic = false,
        TextAlign = align
    };

    /// <summary>
    /// Stacks everything in one column and sizes the window to fit, measuring each line with its real font (which
    /// Windows enlarges at 125 % or 150 % scaling), so translated text wraps instead of being cut off.
    /// </summary>
    private void LayOut()
    {
        int padding = LogicalToDeviceUnits(20);
        int gap = LogicalToDeviceUnits(8);
        int width = LogicalToDeviceUnits(460);
        int inner = width - 2 * padding;
        int y = padding;

        int LabelHeight(Label label, int minLines = 1)
        {
            var lines = Math.Max(minLines, 1);
            var lineHeight = TextRenderer.MeasureText("Ag", label.Font).Height;
            return Math.Max(lineHeight * lines, label.GetPreferredSize(new Size(inner, 0)).Height);
        }
        void Place(Control control, int height, int after)
        {
            control.SetBounds(padding, y, inner, height);
            y += height + after;
        }

        Place(_heading, LabelHeight(_heading), gap);
        Place(_message, LabelHeight(_message), gap + LogicalToDeviceUnits(6));
        Place(_pinLabel, LabelHeight(_pinLabel), LogicalToDeviceUnits(2));
        Place(_pin, _pin.PreferredHeight, gap);
        Place(_timeLabel, LabelHeight(_timeLabel), LogicalToDeviceUnits(2));
        Place(_minutes, _minutes.PreferredSize.Height, gap + LogicalToDeviceUnits(4));

        var text = TextRenderer.MeasureText(_allow.Text, _allow.Font);
        int buttonWidth = Math.Min(inner, Math.Max(LogicalToDeviceUnits(200), text.Width + LogicalToDeviceUnits(40)));
        int buttonHeight = Math.Max(LogicalToDeviceUnits(36), text.Height + LogicalToDeviceUnits(16));
        _allow.SetBounds(padding + (inner - buttonWidth) / 2, y, buttonWidth, buttonHeight);
        y += buttonHeight + gap;

        // Room for a two-line answer from the service, more if it needs it.
        Place(_status, LabelHeight(_status, 2), gap);
        Place(_countdown, LabelHeight(_countdown), gap);

        ClientSize = new Size(width, y - gap + padding);
        if (IsHandleCreated) CenterOnScreen();
    }

    private void CenterOnScreen()
    {
        var screen = Screen.PrimaryScreen?.WorkingArea;
        if (!screen.HasValue) return;
        Left = screen.Value.Left + (screen.Value.Width - Width) / 2;
        Top = screen.Value.Top + Math.Max(0, (screen.Value.Height - Height) / 2);
    }

    // Shown in front of everything, but without taking the keyboard from whatever has it.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
            return cp;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // A full-screen game would hide the box: minimise it, as the limit warning does.
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero && foreground != Handle && NativeMethods.GetWindowRect(foreground, out var rect))
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
            if (rect.Right - rect.Left >= bounds.Width && rect.Bottom - rect.Top >= bounds.Height && bounds.Width > 0)
                NativeMethods.ShowWindow(foreground, NativeMethods.SW_MINIMIZE);
        }
        CenterOnScreen();
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _timer.Stop();
        base.OnFormClosing(e);
    }
}
