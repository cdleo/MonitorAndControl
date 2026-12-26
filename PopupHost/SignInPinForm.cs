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
    int DefaultMinutes,
    string AskPrompt = "",
    string AskText = "",
    string AskNote = "",
    string AskSendingText = "",
    string AskCountdownTemplate = "",
    string AskFailedText = "");

/// <summary>
/// The box the GameHost service opens on the child's desktop for a minute before it signs the account out at
/// bedtime or when PC time is used up. A parent who is at the PC types the PIN and picks how long; the service
/// checks the PIN (with the same lockout as remote changes) and lets the account stay signed in that long.
/// The child can also ask the parent for more time: the service alerts the parent and the account waits, locked,
/// for the answer (the box shows until when, and stays open for the PIN).
///
/// It never takes the keyboard by itself (a game may be in front), and Allow and Ask are mouse-only buttons, so keys
/// the child happens to be pressing can neither send a guess, use up the attempts before a lockout, nor ask.
/// </summary>
public sealed class SignInPinForm : Form
{
    public delegate Task<(bool Ok, string Message)> PinSender(string pin, int minutes);
    public delegate Task<(bool Ok, string Message, int SecondsLeft)> AskSender();

    private static readonly Color Background = Color.FromArgb(30, 30, 46);
    private static readonly Color Accent = Color.FromArgb(255, 200, 100);
    private static readonly Color ErrorColor = Color.FromArgb(255, 150, 150);
    private static readonly Color SuccessColor = Color.FromArgb(150, 230, 150);

    private readonly SignInPinTexts _texts;
    private readonly PinSender _send;
    private readonly AskSender? _askSend;
    private readonly Label _heading;
    private readonly Label? _askPrompt;
    private readonly Button? _ask;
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
    private bool _waiting;

    public SignInPinForm(SignInPinTexts texts, PinSender send, AskSender? ask = null)
    {
        _texts = texts;
        _send = send;
        _askSend = ask;
        _secondsLeft = Math.Max(1, texts.Seconds);

        Text = texts.Title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Background;
        KeyPreview = false;

        _heading = NewLabel(texts.Heading, Accent, new Font("Segoe UI", 16, FontStyle.Bold));
        // Asking is for the child: first, above the parent's PIN. After a "no" a short while ago, only a note.
        var canAsk = ask != null && texts.AskText.Length > 0;
        var askLine = canAsk ? texts.AskPrompt : texts.AskNote;
        if (askLine.Length > 0)
            _askPrompt = NewLabel(askLine, Color.White, new Font("Segoe UI", 10.5f, FontStyle.Bold));
        if (canAsk)
        {
            _ask = new MouseOnlyButton
            {
                Text = texts.AskText,
                UseMnemonic = false,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(70, 70, 100),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                Cursor = Cursors.Hand,
                AutoSize = false
            };
            _ask.FlatAppearance.BorderSize = 0;
            _ask.Click += (_, _) => LastAsk = AskAsync();
        }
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

        Controls.Add(_heading);
        if (_askPrompt != null) Controls.Add(_askPrompt);
        if (_ask != null) Controls.Add(_ask);
        Controls.AddRange(new Control[] { _message, _pinLabel, _pin, _timeLabel, _minutes, _allow, _status, _countdown });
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
    /// <summary>"Ask for more time", when the child may ask (null otherwise).</summary>
    public Button? AskButton => _ask;
    /// <summary>The line above it: what asking does, a note on when the child may ask again, or the answer to asking.</summary>
    public string AskLine => _askPrompt?.Text ?? "";
    public string CountdownText => _countdown.Text;
    /// <summary>The last press of Allow, so a test can wait for the answer.</summary>
    public Task? LastSubmit { get; private set; }
    /// <summary>The last press of Ask for more time.</summary>
    public Task? LastAsk { get; private set; }
    /// <summary>True once the service let the account stay signed in.</summary>
    public bool Allowed { get; private set; }
    /// <summary>True once the parent has been asked and the account waits for the answer.</summary>
    public bool Asked => _waiting;

    private string Countdown(int seconds) => _waiting
        ? _texts.AskCountdownTemplate.Replace("{time}", $"{seconds / 60}:{seconds % 60:00}")
        : _texts.CountdownTemplate.Replace("{seconds}", seconds.ToString());

    private async Task AskAsync()
    {
        if (_busy || Allowed || _waiting || _askSend == null || _ask == null || _askPrompt == null) return;
        _busy = true;
        SetInputEnabled(false);
        _ask.Enabled = false;
        ShowStatus(_texts.AskSendingText, Color.White);
        var (ok, message, secondsLeft) = await _askSend();
        _busy = false;
        SetInputEnabled(true);
        if (!ok)
        {
            ShowStatus(message, ErrorColor);
            if (_secondsLeft == 0) { CloseAfter(3000); return; }
            _ask.Enabled = true;
            return;
        }
        // Waiting for the answer: the box stays (with the PIN, for a parent who is there) and counts down the wait.
        _waiting = true;
        _secondsLeft = Math.Max(1, secondsLeft);
        Controls.Remove(_ask);
        _askPrompt.Text = message;
        _askPrompt.ForeColor = SuccessColor;
        _countdown.Text = Countdown(_secondsLeft);
        ShowStatus("", ErrorColor);
    }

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
            // Nothing left to ask, nor to wait for.
            if (_ask != null) Controls.Remove(_ask);
            if (_askPrompt != null) Controls.Remove(_askPrompt);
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
        if (_askPrompt != null && Controls.Contains(_askPrompt)) Place(_askPrompt, LabelHeight(_askPrompt), gap);
        if (_ask != null && Controls.Contains(_ask))
        {
            var askSize = TextRenderer.MeasureText(_ask.Text, _ask.Font);
            int askWidth = Math.Min(inner, Math.Max(LogicalToDeviceUnits(200), askSize.Width + LogicalToDeviceUnits(40)));
            int askHeight = Math.Max(LogicalToDeviceUnits(36), askSize.Height + LogicalToDeviceUnits(16));
            _ask.SetBounds(padding + (inner - askWidth) / 2, y, askWidth, askHeight);
            y += askHeight + gap + LogicalToDeviceUnits(10);
        }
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
