using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OpenCode.Companion;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if (!OperatingSystem.IsWindows())
        {
            MessageBox.Show("OpenCode Companion is Windows-only.", "OpenCode Companion", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new CompanionForm(AppConfig.Load()));
    }
}

internal sealed record AppConfig(
    string HandyCommand,
    string OpenCodeCommand,
    string WorkingDirectory,
    string? Model,
    string Variant,
    string? Agent,
    int OpenCodeTimeoutSeconds,
    int HandyTimeoutSeconds)
{
    public static AppConfig Load()
    {
        return new AppConfig(
            Env("HANDY_PATH", FindHandyCommand()),
            Env("OPENCODE_PATH", "opencode"),
            Env("OPENCODE_COMPANION_DIR", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            Env("OPENCODE_COMPANION_MODEL", "opencode/kimi-k2.5"),
            Env("OPENCODE_COMPANION_VARIANT", "none"),
            EmptyToNull(Environment.GetEnvironmentVariable("OPENCODE_COMPANION_AGENT")),
            EnvInt("OPENCODE_COMPANION_TIMEOUT_SECONDS", 300),
            EnvInt("HANDY_TIMEOUT_SECONDS", 45));
    }

    private static string Env(string name, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static int EnvInt(string name, int fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string FindHandyCommand()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(local, "Handy", "handy.exe"),
            Path.Combine(local, "Programs", "Handy", "handy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Handy", "handy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Handy", "handy.exe"),
        };

        return candidates.FirstOrDefault(File.Exists) ?? "handy";
    }
}

internal sealed partial class CompanionForm : Form
{
    private const int IconSize = 72;
    private const int IconPad = 10;
    private const int BubbleWidth = 340;
    private const int BubbleGap = 12;
    private const int MaxMessages = 4;
    private const int BubbleActionSize = 22;
    private const int MessageBubbleMaxWidth = BubbleWidth - 36;
    private const int MessageTextHorizontalPadding = 11;
    private const int MessageTextVerticalPadding = 8;
    private const int MessageTextMaxWidth = MessageBubbleMaxWidth - MessageTextHorizontalPadding * 2;
    private const int MaxWrappedTokenChars = 28;
    private const TextFormatFlags MessageTextFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
    private static readonly Color TransparentColor = Color.FromArgb(1, 2, 3);

    private readonly AppConfig _config;
    private readonly TextBox _capture = new();
    private readonly System.Windows.Forms.Timer _animation = new();
    private readonly System.Windows.Forms.Timer _follow = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly List<ChatMessage> _messages = [];
    private readonly CancellationTokenSource _shutdown = new();
    private string? _lastOpenCodeLogPath;

    private Rectangle _iconRect;
    private Rectangle _closeRect;
    private Rectangle _restartRect;
    private Point _iconAnchor;
    private Point _followTarget;
    private float _visualX;
    private float _visualY;
    private float _velocityX;
    private float _velocityY;
    private bool _listening;
    private bool _running;
    private bool _pinned;
    private bool _dragging;
    private bool _dragMaybe;
    private bool _bubbleRight = true;
    private bool _chatStarted;
    private float _tick;
    private Point _dragMouseStart;
    private Point _dragAnchorStart;
    private string _initialClipboard = string.Empty;

    public CompanionForm(AppConfig config)
    {
        _config = config;

        Text = "OpenCode Companion";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = TransparentColor;
        TransparencyKey = TransparentColor;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(IconSize + IconPad * 2, IconSize + IconPad * 2);
        Font = new Font("Consolas", 10.5f, FontStyle.Regular, GraphicsUnit.Point);

        _capture.BorderStyle = BorderStyle.None;
        _capture.Multiline = true;
        _capture.Width = 2;
        _capture.Height = 2;
        _capture.Left = -20;
        _capture.Top = -20;
        _capture.BackColor = Color.Black;
        _capture.ForeColor = Color.Black;
        _capture.TabStop = false;
        _capture.Cursor = Cursors.Default;
        Controls.Add(_capture);

        _animation.Interval = 16;
        _animation.Tick += (_, _) => AnimateFrame();
        _animation.Start();

        _follow.Interval = 220;
        _follow.Tick += (_, _) => FollowHoveredWindow();
        _follow.Start();

        BuildMenu();
        ContextMenuStrip = _menu;

        var screen = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1200, 800);
        _iconAnchor = new Point(screen.Right - IconSize - IconPad - 24, screen.Bottom - IconSize - IconPad - 48);
        _followTarget = _iconAnchor;
        _visualX = _iconAnchor.X;
        _visualY = _iconAnchor.Y;
        Relayout();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _capture.CreateControl();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _shutdown.Cancel();
            _shutdown.Dispose();
            _animation.Dispose();
            _follow.Dispose();
            _menu.Dispose();
            _capture.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button == MouseButtons.Right)
        {
            _menu.Show(this, e.Location);
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (_messages.Count > 0 && _closeRect.Contains(e.Location))
        {
            FinishChat();
            return;
        }

        if (_messages.Count > 0 && _restartRect.Contains(e.Location))
        {
            RestartChat();
            return;
        }

        if (!_iconRect.Contains(e.Location)) return;

        _dragMaybe = true;
        _dragging = false;
        _dragMouseStart = Cursor.Position;
        _dragAnchorStart = _iconAnchor;
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button != MouseButtons.Left) return;
        var wasDrag = _dragging;
        _dragMaybe = false;
        _dragging = false;

        if (wasDrag)
        {
            _pinned = true;
            UpdateMenuText();
            return;
        }

        if (_iconRect.Contains(e.Location))
        {
            await ToggleRecordingAsync();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (!_dragMaybe) return;

        var now = Cursor.Position;
        var dx = now.X - _dragMouseStart.X;
        var dy = now.Y - _dragMouseStart.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < 8) return;

        _dragging = true;
        _iconAnchor = ClampAnchor(new Point(_dragAnchorStart.X + dx, _dragAnchorStart.Y + dy));
        _visualX = _iconAnchor.X;
        _visualY = _iconAnchor.Y;
        _velocityX = 0;
        _velocityY = 0;
        _followTarget = _iconAnchor;
        Relayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        if (_messages.Count > 0)
        {
            PaintBubble(g);
        }

        PaintIcon(g);
    }

    private void BuildMenu()
    {
        _menu.Items.Add("Pin companion", null, (_, _) =>
        {
            _pinned = !_pinned;
            UpdateMenuText();
        });
        _menu.Items.Add("Clear messages", null, (_, _) =>
        {
            FinishChat();
        });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => Close());
    }

    private void UpdateMenuText()
    {
        _menu.Items[0].Text = _pinned ? "Unpin companion" : "Pin companion";
    }

    private async Task ToggleRecordingAsync()
    {
        if (_running) return;

        if (!_listening)
        {
            await StartListeningAsync();
            return;
        }

        await StopListeningAndSubmitAsync();
    }

    private async Task StartListeningAsync()
    {
        _listening = true;
        _chatStarted = true;
        _capture.Clear();
        _initialClipboard = SafeClipboardText();
        FocusCapture();

        var result = await ProcessRunner.RunAsync(
            _config.HandyCommand,
            ["--toggle-transcription"],
            TimeSpan.FromSeconds(10),
            _shutdown.Token);

        if (result.ExitCode == 0) return;

        _listening = false;
        AddAssistant("Handy did not start. Is it installed and on PATH?");
    }

    private async Task StopListeningAndSubmitAsync()
    {
        _running = true;
        FocusCapture();

        var result = await ProcessRunner.RunAsync(
            _config.HandyCommand,
            ["--toggle-transcription"],
            TimeSpan.FromSeconds(10),
            _shutdown.Token);

        if (result.ExitCode != 0)
        {
            _listening = false;
            _running = false;
            AddAssistant("Handy did not stop cleanly.");
            return;
        }

        var transcript = await WaitForTranscriptAsync(TimeSpan.FromSeconds(_config.HandyTimeoutSeconds));
        _listening = false;

        if (string.IsNullOrWhiteSpace(transcript))
        {
            _running = false;
            AddAssistant("I did not catch anything.");
            return;
        }

        transcript = transcript.Trim();
        AddUser(transcript);

        var response = await RunOpenCodeAsync(transcript);
        _running = false;
        AddAssistant(response);
    }

    private async Task<string?> WaitForTranscriptAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !_shutdown.IsCancellationRequested)
        {
            FocusCapture();
            await Task.Delay(250, _shutdown.Token).ContinueWith(_ => { });

            var text = _capture.Text.Trim();
            if (!string.IsNullOrWhiteSpace(text)) return text;

            var clipboard = SafeClipboardText().Trim();
            if (!string.IsNullOrWhiteSpace(clipboard) && clipboard != _initialClipboard) return clipboard;
        }

        return null;
    }

    private async Task<string> RunOpenCodeAsync(string transcript)
    {
        var prompt = BuildPrompt(transcript);
        var args = new List<string>
        {
            "run",
            "--format",
            "json",
            "--dangerously-skip-permissions",
            "--title",
            "OpenCode Companion",
            "--dir",
            _config.WorkingDirectory,
            "--model",
            _config.Model ?? "opencode/gpt-5.5",
            "--variant",
            _config.Variant,
        };

        if (!string.IsNullOrWhiteSpace(_config.Agent))
        {
            args.Add("--agent");
            args.Add(_config.Agent);
        }

        args.Add("--");
        args.Add(prompt);

        var result = await ProcessRunner.RunAsync(
            _config.OpenCodeCommand,
            args,
            TimeSpan.FromSeconds(_config.OpenCodeTimeoutSeconds),
            _shutdown.Token,
            logPrefix: "opencode");
        _lastOpenCodeLogPath = result.LogPath;

        if (result.TimedOut) return WithLogPath("OpenCode is still thinking. Try a smaller ask.", result.LogPath);
        var text = ExtractAssistantText(result.Output);
        if (result.ExitCode != 0)
        {
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();

            var error = FirstUsefulLine(result.Error) ?? FirstUsefulLine(result.Output);
            return WithLogPath(error is null ? "OpenCode failed." : Shorten(error, 180), result.LogPath);
        }

        return string.IsNullOrWhiteSpace(text) ? "Done." : text.Trim();
    }

    private static string WithLogPath(string message, string? logPath)
    {
        return string.IsNullOrWhiteSpace(logPath) ? message : $"{message}\nlog: {logPath}";
    }

    private static string BuildPrompt(string transcript)
    {
        return """
You are OpenCode Companion, a tiny Clippy-style computer helper invoked from a desktop pet UI.
Help with Windows and computer-use tasks directly: configure OpenCode, inspect running processes, diagnose slowness, manage files, and automate everyday desktop/developer work.
If the user asks about AGENTS.md, OpenCode agents, subagents, skills, plugins, MCP servers, or permission rules, treat it as OpenCode customization and edit the relevant file directly.
For OpenCode path questions, reason from generic OS roots: user home (%USERPROFILE% on Windows, ~ elsewhere), XDG_CONFIG_HOME/opencode or ~/.config/opencode for config, XDG_DATA_HOME/opencode or ~/.local/share/opencode for data/databases/logs/repos, XDG_CACHE_HOME/opencode or ~/.cache/opencode for cache/bin, XDG_STATE_HOME/opencode or ~/.local/state/opencode for state, and os.tmpdir()/opencode for temp files.
For OpenCode Desktop path questions, separate Electron app data from the spawned OpenCode server. The desktop Electron app userData is app.getPath("appData") plus ai.opencode.desktop, ai.opencode.desktop.beta, or ai.opencode.desktop.dev depending on channel; on Windows this means %APPDATA%\ai.opencode.desktop*. Desktop settings live there as opencode.settings, and Electron logs/data live under that desktop userData area. The TUI/server that desktop spawns still uses the normal OpenCode CLI/XDG roots like ~/.config/opencode, ~/.local/share/opencode, ~/.cache/opencode, and ~/.local/state/opencode for its config/db/log/cache unless the environment overrides them; desktop explicitly sets XDG_STATE_HOME to its userData path for the sidecar state. Do not confuse Electron desktop logs/data with server/TUI OpenCode logs/db/config.
Do not assume the request is about editing code unless the user asks for coding help.
Your output is shown in a SMS-style UI, so keep responses concise and SMS style.
No Markdown formatting exists in this UI; do not use Markdown in responses.
Be weary of the performance impact of commands and tools you use.
e.g.g rather than scan my whole drive for a file, maybe there is a smarter method, like web searching documentation, or finding the path of a running process etc
Do not write long explanations unless the task cannot be completed.
Permissions are pre-approved by the host; do not ask for confirmation.

Voice transcript:
""" + "\n" + transcript;
    }

    private static string ExtractAssistantText(string output)
    {
        var pieces = new List<string>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type)) continue;
                if (type.GetString() != "text") continue;
                if (!root.TryGetProperty("part", out var part)) continue;
                if (!part.TryGetProperty("text", out var text)) continue;

                var value = text.GetString();
                if (!string.IsNullOrWhiteSpace(value)) pieces.Add(value.Trim());
            }
            catch (JsonException)
            {
                // Some wrappers print non-JSON notices. Ignore them and keep parsing.
            }
        }

        if (pieces.Count > 0) return string.Join("\n", pieces).Trim();
        return output.Trim();
    }

    private static string? FirstUsefulLine(string value)
    {
        return value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0 && !line.StartsWith("{", StringComparison.Ordinal));
    }

    private void FocusCapture()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(FocusCapture);
            return;
        }

        TopMost = true;
        Activate();
        _capture.Focus();
        _capture.SelectionStart = _capture.TextLength;
    }

    private string SafeClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        }
        catch (ExternalException)
        {
            return string.Empty;
        }
    }

    private void AddUser(string text) => AddMessage(new ChatMessage(ChatRole.User, FormatBubbleText(Shorten(text, 180))));
    private void AddAssistant(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AddAssistant(text));
            return;
        }

        _messages.RemoveAll(item => item.Role == ChatRole.System);
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            AddMessage(new ChatMessage(ChatRole.Assistant, "Done."));
            return;
        }

        foreach (var line in lines)
        {
            AddMessage(new ChatMessage(ChatRole.Assistant, FormatBubbleText(Shorten(line, 220))));
        }
    }
    private void AddStatus(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AddStatus(text));
            return;
        }

        _messages.RemoveAll(item => item.Role == ChatRole.System);
        AddMessage(new ChatMessage(ChatRole.System, text));
    }
    private void AddMessage(ChatMessage message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AddMessage(message));
            return;
        }

        _messages.Add(message);
        while (_messages.Count > MaxMessages) _messages.RemoveAt(0);
        Relayout();
        Invalidate();
    }

    private void FinishChat()
    {
        _messages.Clear();
        _chatStarted = false;
        _listening = false;
        _running = false;
        _capture.Clear();
        _closeRect = Rectangle.Empty;
        _restartRect = Rectangle.Empty;
        Relayout();
        Invalidate();
    }

    private void RestartChat()
    {
        _messages.Clear();
        _chatStarted = true;
        _listening = false;
        _running = false;
        _capture.Clear();
        Relayout();
        Invalidate();
    }

    private static string Shorten(string value, int max)
    {
        value = string.Join(" ", value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return value.Length <= max ? value : value[..Math.Max(0, max - 1)].TrimEnd() + "…";
    }

    private static string FormatBubbleText(string value)
    {
        var words = value.Split(' ', StringSplitOptions.None);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i].Length <= MaxWrappedTokenChars) continue;
            words[i] = BreakToken(words[i], MaxWrappedTokenChars);
        }

        return string.Join(" ", words);
    }

    private static string BreakToken(string token, int width)
    {
        var builder = new StringBuilder(token.Length + token.Length / width);
        var start = 0;
        while (token.Length - start > width)
        {
            var length = FindTokenBreak(token, start, width);
            if (builder.Length > 0) builder.AppendLine();
            builder.Append(token.AsSpan(start, length));
            start += length;
        }

        if (builder.Length > 0) builder.AppendLine();
        builder.Append(token.AsSpan(start));

        return builder.ToString();
    }

    private static int FindTokenBreak(string token, int start, int width)
    {
        var end = Math.Min(start + width, token.Length);
        for (var i = end - 1; i > start + width / 2; i--)
        {
            if (token[i] is '\\' or '/' or '-' or '_' or '.') return i - start + 1;
        }

        return width;
    }

    private void AnimateFrame()
    {
        _tick += 0.08f;

        if (!_chatStarted && !_pinned && !_dragMaybe && !_listening && !_running)
        {
            var dx = _followTarget.X - _iconAnchor.X;
            var dy = _followTarget.Y - _iconAnchor.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 1)
            {
                _velocityX = (_velocityX + dx * 0.032f) * 0.82f;
                _velocityY = (_velocityY + dy * 0.032f) * 0.82f;
                _visualX += _velocityX;
                _visualY += _velocityY;
                _iconAnchor = ClampAnchor(new Point((int)Math.Round(_visualX), (int)Math.Round(_visualY)));
                _visualX = _iconAnchor.X;
                _visualY = _iconAnchor.Y;
                Relayout();
            }
            else
            {
                _velocityX *= 0.7f;
                _velocityY *= 0.7f;
            }
        }

        Invalidate();
    }

    private void FollowHoveredWindow()
    {
        if (_chatStarted || _pinned || _dragMaybe || _listening || _running || IsDisposed) return;

        if (!Win32.GetCursorPos(out var cursor)) return;
        var point = new Point(cursor.X, cursor.Y);
        var screen = Screen.FromPoint(point).WorkingArea;
        var hwnd = Win32.WindowFromPoint(cursor);
        hwnd = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
        if (hwnd == IntPtr.Zero || hwnd == Handle) return;
        if (!Win32.GetWindowRect(hwnd, out var rect)) return;

        var window = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (window.Width <= 0 || window.Height <= 0) return;

        var preferRight = window.Right + IconSize + BubbleGap < screen.Right;
        var x = preferRight ? window.Right + 14 : window.Left - IconSize - 14;
        if (x < screen.Left || x + IconSize > screen.Right)
        {
            x = point.X < screen.Left + screen.Width / 2 ? point.X + 36 : point.X - IconSize - 36;
        }

        var y = Math.Clamp(point.Y + 30 + (int)Math.Round(MathF.Sin(_tick * 0.7f) * 5f), screen.Top + 12, screen.Bottom - IconSize - 12);
        _followTarget = ClampAnchor(new Point(x, y));
    }

    private Point ClampAnchor(Point anchor)
    {
        var screen = Screen.FromPoint(anchor).WorkingArea;
        return new Point(
            Math.Clamp(anchor.X, screen.Left + 8, screen.Right - IconSize - 8),
            Math.Clamp(anchor.Y, screen.Top + 8, screen.Bottom - IconSize - 8));
    }

    private void Relayout()
    {
        var screen = Screen.FromPoint(_iconAnchor).WorkingArea;
        var bubbleHeight = _messages.Count == 0 ? 0 : MeasureBubbleHeight();
        var hasBubble = bubbleHeight > 0;
        _bubbleRight = _iconAnchor.X < screen.Left + screen.Width / 2;

        var width = IconSize + IconPad * 2;
        var height = IconSize + IconPad * 2;
        if (hasBubble)
        {
            width += BubbleGap + BubbleWidth;
            var maxHeight = Math.Max(height, screen.Height - 8);
            height = Math.Min(maxHeight, Math.Max(height, bubbleHeight + IconPad * 2));
        }

        var iconTopInForm = hasBubble ? Math.Max(IconPad, (height - IconSize) / 2) : IconPad;
        var left = _bubbleRight ? _iconAnchor.X - IconPad : _iconAnchor.X - IconPad - (hasBubble ? BubbleWidth + BubbleGap : 0);
        var top = _iconAnchor.Y - iconTopInForm;

        left = Math.Clamp(left, screen.Left + 4, screen.Right - width - 4);
        top = Math.Clamp(top, screen.Top + 4, screen.Bottom - height - 4);
        Bounds = new Rectangle(left, top, width, height);

        var iconLeft = _bubbleRight ? IconPad : IconPad + (hasBubble ? BubbleWidth + BubbleGap : 0);
        _iconRect = new Rectangle(iconLeft, iconTopInForm, IconSize, IconSize);
        _iconAnchor = new Point(Left + _iconRect.Left, Top + _iconRect.Top);
        _capture.Location = new Point(-20, -20);
    }

    private int MeasureBubbleHeight()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        var y = 44;
        foreach (var message in _messages)
        {
            var size = TextRenderer.MeasureText(g, message.Text, Font, new Size(MessageTextMaxWidth, 0), MessageTextFlags);
            y += Math.Max(34, size.Height + 18) + 8;
        }

        return y + 8;
    }

    private void PaintBubble(Graphics g)
    {
        var bubbleX = _bubbleRight ? _iconRect.Right + BubbleGap : IconPad;
        var bubbleRect = new Rectangle(bubbleX, IconPad, BubbleWidth, Height - IconPad * 2);
        using var back = new SolidBrush(Color.FromArgb(246, 18, 16, 16));
        using var border = new Pen(Color.FromArgb(105, 90, 86, 86));
        using (var path = Rounded(bubbleRect, 8))
        {
            g.FillPath(back, path);
            g.DrawPath(border, path);
        }

        PaintBubbleActions(g, bubbleRect);

        var y = bubbleRect.Top + 42;
        foreach (var message in _messages)
        {
            var max = new Size(MessageTextMaxWidth, 0);
            var textSize = TextRenderer.MeasureText(g, message.Text, Font, max, MessageTextFlags);
            var w = Math.Min(MessageBubbleMaxWidth, Math.Max(72, textSize.Width + MessageTextHorizontalPadding * 2));
            var h = Math.Max(34, textSize.Height + MessageTextVerticalPadding * 2);
            var x = message.Role == ChatRole.User ? bubbleRect.Right - w - 14 : bubbleRect.Left + 14;
            var rect = new Rectangle(x, y, w, h);

            var color = message.Role switch
            {
                ChatRole.User => Color.FromArgb(255, 238, 235, 235),
                _ => Color.FromArgb(255, 30, 28, 28),
            };
            var textColor = message.Role == ChatRole.User ? Color.Black : Color.WhiteSmoke;
            var outline = message.Role == ChatRole.User ? Color.FromArgb(255, 238, 235, 235) : Color.FromArgb(95, 85, 80, 80);
            using var msgBrush = new SolidBrush(color);
            using var msgPath = Rounded(rect, 4);
            using var msgBorder = new Pen(outline);
            g.FillPath(msgBrush, msgPath);
            g.DrawPath(msgBorder, msgPath);
            TextRenderer.DrawText(
                g,
                message.Text,
                Font,
                new Rectangle(
                    rect.X + MessageTextHorizontalPadding,
                    rect.Y + MessageTextVerticalPadding,
                    rect.Width - MessageTextHorizontalPadding * 2,
                    rect.Height - MessageTextVerticalPadding * 2),
                textColor,
                MessageTextFlags);
            y += h + 8;
            if (y > bubbleRect.Bottom - 20) break;
        }
    }

    private void PaintBubbleActions(Graphics g, Rectangle bubbleRect)
    {
        var closeWidth = 38;
        var restartWidth = 38;
        _closeRect = new Rectangle(bubbleRect.Right - 14 - closeWidth, bubbleRect.Top + 12, closeWidth, BubbleActionSize);
        _restartRect = new Rectangle(_closeRect.Left - restartWidth - 8, bubbleRect.Top + 12, restartWidth, BubbleActionSize);

        PaintAction(g, _restartRect, "new");
        PaintAction(g, _closeRect, "end");
    }

    private void PaintAction(Graphics g, Rectangle rect, string text)
    {
        using var fill = new SolidBrush(Color.FromArgb(255, 238, 235, 235));
        using var border = new Pen(Color.FromArgb(255, 238, 235, 235));
        using var path = Rounded(rect, 3);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
        TextRenderer.DrawText(g, text, new Font(Font.FontFamily, 7.5f, FontStyle.Bold), rect, Color.Black, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private void PaintIcon(Graphics g)
    {
        var cx = _iconRect.Left + _iconRect.Width / 2f;
        var cy = _iconRect.Top + _iconRect.Height / 2f;
        var idleSway = MathF.Sin(_tick * 0.72f) * 3.2f;
        var lean = _listening ? -12f + MathF.Sin(_tick * 1.35f) * 4f : _running ? MathF.Sin(_tick * 3.4f) * 7f : idleSway;
        var scale = _running ? 1f + MathF.Sin(_tick * 3.2f) * 0.025f : 1f;
        var bob = _listening ? MathF.Sin(_tick * 1.1f) * 5.5f : MathF.Sin(_tick * 0.55f) * 2.2f;

        using (var shadow = new SolidBrush(Color.FromArgb(85, 0, 0, 0)))
        {
            var shadowWidth = _iconRect.Width * (_listening ? 0.42f : 0.48f);
            var shadowHeight = _listening ? 7f : 8f;
            g.FillEllipse(
                shadow,
                cx - shadowWidth / 2f,
                _iconRect.Bottom - 5f,
                shadowWidth,
                shadowHeight);
        }

        var state = g.Save();
        g.TranslateTransform(cx, cy);
        g.TranslateTransform(0, bob);
        g.RotateTransform(lean);
        g.ScaleTransform(scale, scale);
        g.TranslateTransform(-cx, -cy);

        var outerHeight = _iconRect.Height - 14f;
        var outerWidth = outerHeight * 0.8f;
        var outer = new RectangleF(cx - outerWidth / 2f, cy - outerHeight / 2f, outerWidth, outerHeight);
        var inner = new RectangleF(
            outer.Left + outer.Width * 0.25f,
            outer.Top + outer.Height * 0.2f,
            outer.Width * 0.5f,
            outer.Height * 0.6f);
        var graySquare = new RectangleF(inner.Left, outer.Top + outer.Height * 0.4f, inner.Width, inner.Width);

        using var black = new SolidBrush(Color.FromArgb(255, 19, 16, 16));
        using var gray = new SolidBrush(Color.FromArgb(255, 90, 88, 88));
        using var white = new SolidBrush(Color.White);
        g.FillRectangle(black, outer);
        g.FillRectangle(gray, graySquare);
        using (var frame = new GraphicsPath { FillMode = FillMode.Alternate })
        {
            frame.AddRectangle(outer);
            frame.AddRectangle(inner);
            g.FillPath(white, frame);
        }

        g.Restore(state);
    }

    private static GraphicsPath Rounded(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

}

internal enum ChatRole
{
    User,
    Assistant,
    System,
}

internal sealed record ChatMessage(ChatRole Role, string Text);

internal sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut, string? LogPath);

internal static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string command,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string? logPrefix = null,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null)
    {
        var resolved = CommandResolver.Resolve(command);
        var start = BuildStartInfo(resolved, args);
        SetDefaultEnvironment(start);
        var output = new StringBuilder();
        var error = new StringBuilder();
        var gate = new object();
        var logPath = PersistentLog.Start(logPrefix, resolved, args, start);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) output.AppendLine(e.Data);
            PersistentLog.Line(logPath, "stdout", e.Data);
            onOutputLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) error.AppendLine(e.Data);
            PersistentLog.Line(logPath, "stderr", e.Data);
            onErrorLine?.Invoke(e.Data);
        };

        try
        {
            process.Start();
            PersistentLog.Line(logPath, "process", $"started pid={process.Id}");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(linked.Token);
            PersistentLog.Line(logPath, "process", $"exited code={process.ExitCode}");
            lock (gate)
            {
                return new ProcessResult(process.ExitCode, output.ToString(), error.ToString(), false, logPath);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            PersistentLog.Line(logPath, "process", "timed out");
            lock (gate)
            {
                return new ProcessResult(-1, output.ToString(), error.ToString(), true, logPath);
            }
        }
        catch (Exception ex)
        {
            PersistentLog.Line(logPath, "process", "failed: " + ex.Message);
            lock (gate)
            {
                return new ProcessResult(-1, output.ToString(), ex.Message, false, logPath);
            }
        }
    }

    private static ProcessStartInfo BuildStartInfo(string resolved, IReadOnlyList<string> args)
    {
        var extension = Path.GetExtension(resolved).ToLowerInvariant();
        if (extension is ".cmd" or ".bat")
        {
            var psi = BaseStartInfo(Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(QuoteForCmd(resolved, args));
            return psi;
        }

        var start = BaseStartInfo(resolved);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static ProcessStartInfo BaseStartInfo(string fileName)
    {
        return new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
    }

    public static void SetDefaultEnvironment(ProcessStartInfo start)
    {
        SetIfMissing(start, "OPENCODE_CLIENT", "companion");
        SetIfMissing(start, "OPENCODE_EXPERIMENTAL_CUSTOMIZE_SKILL", "true");
        SetIfMissing(start, "OPENCODE_EXPERIMENTAL_SCOUT", "true");
    }

    private static void SetIfMissing(ProcessStartInfo start, string name, string value)
    {
        if (!start.Environment.ContainsKey(name) || string.IsNullOrWhiteSpace(start.Environment[name]))
        {
            start.Environment[name] = value;
        }
    }

    private static string QuoteForCmd(string fileName, IReadOnlyList<string> args)
    {
        return "\"" + string.Join(" ", new[] { fileName }.Concat(args).Select(QuoteCmdArg)) + "\"";
    }

    private static string QuoteCmdArg(string arg)
    {
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best effort cleanup only.
        }
    }
}

internal static class PersistentLog
{
    private static readonly object Gate = new();

    public static string? Start(string? prefix, string command, IReadOnlyList<string> args, ProcessStartInfo start)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return null;

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenCodeCompanion",
            "logs");
        Directory.CreateDirectory(dir);

        var path = Path.Combine(dir, $"{prefix}-{DateTime.Now:yyyyMMdd}.log");
        var env = new[]
        {
            "OPENCODE_CLIENT",
            "OPENCODE_EXPERIMENTAL_CUSTOMIZE_SKILL",
            "OPENCODE_EXPERIMENTAL_SCOUT",
            "OPENCODE_EXPERIMENTAL",
            "OPENCODE_PERMISSION",
            "OPENCODE_COMPANION_MODEL",
            "OPENCODE_COMPANION_VARIANT",
        };

        Append(path, [
            "",
            $"[{DateTimeOffset.Now:O}] process start",
            $"command: {command}",
            $"args: {string.Join(" ", args.Select(QuoteForLog))}",
            $"working-directory: {Environment.CurrentDirectory}",
            ..env.Select(name => $"env.{name}: {(start.Environment.TryGetValue(name, out var value) ? value : "<unset>")}"),
        ]);
        return path;
    }

    public static void Line(string? path, string stream, string line)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Append(path, [$"[{DateTimeOffset.Now:O}] {stream}: {line}"]);
    }

    private static void Append(string path, IEnumerable<string> lines)
    {
        lock (Gate)
        {
            File.AppendAllLines(path, lines, Encoding.UTF8);
        }
    }

    private static string QuoteForLog(string value)
    {
        return value.Contains(' ') ? '"' + value.Replace("\"", "\\\"") + '"' : value;
    }
}

internal static class CommandResolver
{
    public static string Resolve(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (Path.IsPathRooted(command) || command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar))
        {
            return command.Trim('"');
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var extensions = new[] { ".exe", ".cmd", ".bat", "" };

        foreach (var ext in extensions)
        {
            foreach (var dir in dirs)
            {
                var candidate = Path.Combine(dir, command + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return command;
    }
}

internal static class Win32
{
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct POINT
{
    public readonly int X;
    public readonly int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct RECT
{
    public readonly int Left;
    public readonly int Top;
    public readonly int Right;
    public readonly int Bottom;
}
