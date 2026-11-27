using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

internal static class Controller
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice
    {
        internal IntPtr Handle;
        internal uint Type;
    }

    internal struct State
    {
        internal uint Y, Buttons;

        internal int? Notch
        {
            get
            {
                // The OHC-PC01 uses joystick buttons 7 through 10, most significant bit first.
                uint bits = Buttons >> 6;
                int code = (int)(((bits & 1) << 3) | ((bits & 2) << 1) |
                    ((bits & 4) >> 1) | ((bits & 8) >> 3));
                return code == 0 ? (int?)null : code - 10;
            }
        }

        internal int Direction
        {
            get { return Y < 16384 ? 1 : Y > 49151 ? -1 : 0; }
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceList([Out] RawDevice[] devices, ref uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder data, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    private static readonly object Gate = new object();
    private static State latest;
    private static bool connected;

    private static string FindDevice()
    {
        uint size = (uint)Marshal.SizeOf(typeof(RawDevice));
        uint count = 0;
        if (GetRawInputDeviceList(null, ref count, size) != 0 || count == 0) return null;
        var devices = new RawDevice[count];
        if (GetRawInputDeviceList(devices, ref count, size) == UInt32.MaxValue) return null;
        for (int i = 0; i < count; i++)
        {
            if (devices[i].Type != 2) continue;
            uint length = 0;
            if (GetRawInputDeviceInfo(devices[i].Handle, 0x20000007, null, ref length) != 0 || length == 0)
                continue;
            var path = new StringBuilder((int)length);
            GetRawInputDeviceInfo(devices[i].Handle, 0x20000007, path, ref length);
            string name = path.ToString();
            if (name.IndexOf("vid_0079&pid_0006#", StringComparison.OrdinalIgnoreCase) >= 0)
                return name;
        }
        return null;
    }

    internal static void Start()
    {
        Task.Run(async delegate
        {
            var report = new byte[9];
            while (true)
            {
                try
                {
                    string path = FindDevice();
                    if (path != null)
                    using (var handle = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
                    {
                        if (!handle.IsInvalid)
                        using (var stream = new FileStream(handle, FileAccess.Read, report.Length, true))
                        {
                            lock (Gate) connected = true;
                            while (await stream.ReadAsync(report, 0, report.Length).ConfigureAwait(false) == report.Length)
                            {
                                // The HID report starts with its report ID, then the stick axes.
                                lock (Gate) latest = new State
                                {
                                    Y = (uint)report[2] * 257,
                                    Buttons = (uint)((report[6] >> 4) | (report[7] << 4))
                                };
                            }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                lock (Gate) { connected = false; latest = default(State); }
                await Task.Delay(650).ConfigureAwait(false);
            }
        });
    }

    internal static bool Read(out State state)
    {
        lock (Gate)
        {
            state = latest;
            return connected;
        }
    }
}

internal static class Game
{
    private static readonly string KeyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        @"My Games\TrainSimWorld5\Saved\Config\CommAPIKey.txt");
    private const int RequestSpacingMs = 20;
    private static readonly Stopwatch RequestClock = Stopwatch.StartNew();
    private static long lastRequest = -100;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
    private delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowVisitor visitor, IntPtr data);

    private static bool IsGameWindow(IntPtr window)
    {
        var text = new StringBuilder(128);
        return window != IntPtr.Zero && GetWindowText(window, text, text.Capacity) > 0 &&
            text.ToString().StartsWith("Train Sim World 5", StringComparison.Ordinal);
    }

    internal static bool IsForeground() { return IsGameWindow(GetForegroundWindow()); }

    internal static bool Running()
    {
        var processes = Process.GetProcessesByName("TrainSimWorld");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    internal static void Focus()
    {
        EnumWindows((window, data) =>
        {
            if (!IsGameWindow(window)) return true;
            if (IsIconic(window)) ShowWindowAsync(window, 9);
            SetForegroundWindow(window);
            return false;
        }, IntPtr.Zero);
    }

    internal static void Launch()
    {
        if (Running())
            throw new InvalidOperationException("TSW 正在运行。若当前未启用接口，请正常退出后再启动。");
        using (var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
        {
            string path = steam == null ? null : steam.GetValue("SteamExe") as string;
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new InvalidOperationException("找不到 Steam。请在游戏的 Steam 启动选项中添加 -HTTPAPI。");
            var start = new ProcessStartInfo(path, "-applaunch 2967990 -HTTPAPI")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path)
            };
            using (Process.Start(start)) { }
        }
    }

    private static async Task<Dictionary<string, object>> Request(string route, string method,
        Func<bool> canWrite = null, int attempts = 3, bool requireSuccess = true)
    {
        for (int attempt = 0; ; attempt++)
        {
            int spacing = attempt == 0 ? RequestSpacingMs : 75;
            int wait = (int)Math.Max(0, spacing - (RequestClock.ElapsedMilliseconds - lastRequest));
            if (wait > 0) await Task.Delay(wait).ConfigureAwait(false);
            if (canWrite != null && (!IsForeground() || !canWrite()))
                return null;
            lastRequest = RequestClock.ElapsedMilliseconds;
            try { return await Send(route, method, requireSuccess).ConfigureAwait(false); }
            catch (WebException ex)
            {
                if (ex.Response != null) ex.Response.Dispose();
                if (attempt + 1 >= attempts || method == "PATCH") throw;
            }
        }
    }

    private static async Task<Dictionary<string, object>> Send(string route, string method, bool requireSuccess)
    {
        if (!File.Exists(KeyPath))
            throw new InvalidOperationException("请用 -HTTPAPI 启动 TSW5。");
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:31270/" + route);
        request.Proxy = null;
        request.KeepAlive = false;
        request.Method = method;
        request.Headers["DTGCommKey"] = File.ReadAllText(KeyPath).Trim();
        if (method == "PATCH") request.ContentLength = 0;
        using (var timeout = new System.Threading.CancellationTokenSource(1300))
        using (timeout.Token.Register(request.Abort))
        using (var response = await request.GetResponseAsync().ConfigureAwait(false))
        using (var reader = new StreamReader(response.GetResponseStream()))
        {
            var result = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                await reader.ReadToEndAsync().ConfigureAwait(false));
            object status;
            if (requireSuccess && (result == null || !result.TryGetValue("Result", out status) ||
                !String.Equals(status as string, "Success")))
                throw new InvalidOperationException("游戏接口没有返回有效的驾驶室控制数据。");
            return result;
        }
    }

    internal static async Task<object> Get(string endpoint, string field, int attempts = 3)
    {
        var reply = await Request("get/CurrentDrivableActor" + endpoint, "GET", attempts: attempts).ConfigureAwait(false);
        var values = (Dictionary<string, object>)reply["Values"];
        return values[field];
    }

    internal static async Task<string> ReadCab()
    {
        try { return await Get(".ObjectName", "ObjectName", attempts: 1).ConfigureAwait(false) as string; }
        catch (Exception) { return null; }
    }

    internal static async Task<bool> HasApi()
    {
        // The info route is available without a drivable actor in the current session.
        try { return await Request("info", "GET", attempts: 1, requireSuccess: false).ConfigureAwait(false) != null; }
        catch (Exception) { return false; }
    }

    internal static async Task<bool> Set(string endpoint, double value, string cab, Func<bool> canWrite,
        double tolerance = 0.005)
    {
        if (!String.Equals((string)await Get(".ObjectName", "ObjectName").ConfigureAwait(false), cab))
            return false;
        string route = "set/CurrentDrivableActor/" + endpoint + "?Value=" +
            value.ToString("G", CultureInfo.InvariantCulture);
        double? previous = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (await Request(route, "PATCH", canWrite).ConfigureAwait(false) == null)
                    return false;
            }
            catch (WebException) { } // The game may have received the write before closing the connection.
            double current = Convert.ToDouble(await Get("/" + endpoint, "InputValue").ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (Math.Abs(current - value) <= tolerance) return true;
            // Handles can keep moving after a write or stop momentarily at a gate.
            if (previous.HasValue && Math.Abs(current - previous.Value) <= 0.005)
                await Task.Delay(80).ConfigureAwait(false);
            previous = current;
        }
        return false;
    }

}

internal sealed class TrainProfile
{
    private static readonly double[] SteppedBrakes = { -0.2, -0.4, -0.6 };
    private static readonly double[] SteppedPower = { 0.25, 0.5, 0.75, 1.0 };
    private static readonly double[] ElectrostarDirections = { -0.5, 0, 0.5 };

    private static readonly TrainProfile[] Profiles =
    {
        new TrainProfile("Class 377/2 · 西海岸主线", "RVM_EMK_SN_Class377-2_DMCO_", "A", "B",
            "PowerHandle", "Reverser", SteppedBrakes, SteppedPower, 0, -1, ElectrostarDirections),
        new TrainProfile("Class 377/4 · 布莱顿主线", "RVM_LBN_SN_Class377-4_DMCO_", "A", "B",
            "PowerHandle", "Reverser", SteppedBrakes, SteppedPower, 0, -1, ElectrostarDirections),
        new TrainProfile("Class 387/2 · 布莱顿主线", "RVM_LBN_GX_Class387_DMCO_", "A", "B",
            "PowerHandle", "Reverser", SteppedBrakes, SteppedPower, 0, -1, null),
        new TrainProfile("Class 323 · 训练中心", "RVM_TTC_Class323_DMS_", "A", "B",
            "PowerBrakeHandle", "Reverser", SteppedBrakes, SteppedPower, 0, -1,
            new[] { 0.0, 0.333, 0.667 }),
        // Invert the Class 350 lever's response curve at 12.5–100% brake and power levels 1–4.
        new TrainProfile("Class 350/1 · 西海岸主线", "RVM_LNWR_Class350-1_DMS", "1", "2",
            "IrregularLever_ThrottleBrake", "IrregularLever_Reverser",
            new[] { 0.422864, 0.369598, 0.316332, 0.263065, 0.209799, 0.156533, 0.103266, 0.05 },
            new[] { 0.661654, 0.774436, 0.887218, 1.0 }, 0.5, -0.1,
            new[] { 0.005, 0.33, 0.66 })
    };

    internal readonly string Name, PowerEndpoint, ReverserEndpoint;
    private readonly string cabA, cabB, reverserNode;
    private readonly double[] brakes, power, directions;
    private readonly double neutral, emergency;

    private TrainProfile(string name, string prefix, string endA, string endB, string powerNode,
        string reverserNode, double[] brakes, double[] power, double neutral, double emergency,
        double[] directions)
    {
        Name = name;
        cabA = prefix + endA + "_C";
        cabB = prefix + endB + "_C";
        PowerEndpoint = powerNode + ".InputValue";
        ReverserEndpoint = reverserNode + ".InputValue";
        this.reverserNode = reverserNode;
        this.brakes = brakes;
        this.power = power;
        this.neutral = neutral;
        this.emergency = emergency;
        this.directions = directions;
    }

    internal static TrainProfile ForCab(string objectName)
    {
        foreach (var profile in Profiles)
        {
            if (MatchesCab(objectName, profile.cabA) || MatchesCab(objectName, profile.cabB))
                return profile;
        }
        return null;
    }

    private static bool MatchesCab(string objectName, string className)
    {
        return objectName.Equals(className, StringComparison.OrdinalIgnoreCase) ||
            objectName.StartsWith(className + "_", StringComparison.OrdinalIgnoreCase);
    }

    internal bool HasGraduatedBrake { get { return brakes.Length == 8; } }
    internal int ReverserInterlockNotch { get { return HasGraduatedBrake ? -8 : 0; } }

    internal int TargetNotch(int notch)
    {
        return notch == -9 ? -9 : Math.Max(-brakes.Length, Math.Min(power.Length, notch));
    }

    internal double PowerValue(int notch)
    {
        if (notch == -9) return emergency;
        if (notch < 0) return brakes[-notch - 1];
        return notch == 0 ? neutral : power[notch - 1];
    }

    internal int PowerNotchAtOrBelow(double input)
    {
        for (int i = power.Length - 1; i >= 0; i--)
        {
            if (input >= power[i] - 0.006) return i + 1;
        }
        return 0;
    }

    internal async Task<double[]> ReverserPositions()
    {
        if (directions != null) return directions;
        // Class 387/2 has four evenly spaced positions in order: reverse, neutral, forward, off.
        // Read the endpoints from the game because this model uses a different linear input range.
        string path = "/" + reverserNode + ".Function.";
        int count = Convert.ToInt32(await Game.Get(path + "GetNotchCount", "ReturnValue"));
        double min = Convert.ToDouble(await Game.Get(path + "GetMinimumInputValue", "ReturnValue"));
        double max = Convert.ToDouble(await Game.Get(path + "GetMaximumInputValue", "ReturnValue"));
        if (count != 4 || Double.IsNaN(min) || Double.IsInfinity(max) || !(min < max))
            throw new InvalidOperationException("游戏报告的换向器档位与车型配置不一致。");
        double step = (max - min) / 3;
        return new[] { min, min + step, min + 2 * step };
    }
}

internal sealed class Bridge : Form
{
    private sealed class BridgeButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled || FlatStyle != FlatStyle.Flat)
            {
                base.OnPaint(e);
                return;
            }

            e.Graphics.Clear(BackColor);
            using (var border = new Pen(FlatAppearance.BorderColor))
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(153, 169, 185),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    private readonly Label device = new Label();
    private readonly Label api = new Label();
    private readonly Label cab = new Label();
    private readonly Label output = new Label();
    private readonly CheckBox nightMode = new CheckBox();
    private readonly CheckBox reverser = new CheckBox();
    private readonly Button toggle = new BridgeButton();
    private readonly Button launch = new Button();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private const string SettingsKey = @"Software\OHC-PC01A-TSW5";
    private const int DwmUseDarkMode = 20;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const int DwmDefaultColor = -1;
    private const int NotchSettlingMs = 32;
    private const int PowerStepHoldMs = 55;
    private readonly Timer timer = new Timer { Interval = 15 };
    private volatile bool active;
    private bool gameFocused, busy, alignOnEntry;
    private bool apiConnected, cabConnected;
    private int? pending, stable, sentPower, sentDirection;
    private int? powerTransitionTarget;
    private long pendingSince, nextCheck, invalidSince = -1;
    private long nextPowerStep;
    private string cabName;
    private TrainProfile profile;
    private double[] reverserPositions;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private Bridge()
    {
        Text = "OHC-PC01A · Train Sim World 5";
        ClientSize = new Size(560, 301);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 10);
        var title = new Label { Text = "TSW5  电力动车组控制器桥接", Font = new Font(Font, FontStyle.Bold) };
        Place(title, 19, 18, 388, 30);
        nightMode.Text = "黑夜模式";
        nightMode.Checked = ReadNightMode();
        nightMode.CheckedChanged += delegate
        {
            ApplyTheme();
            SaveNightMode();
        };
        Place(nightMode, 430, 16, 109, 28);
        Place(device, 19, 58, 520, 27);
        Place(api, 19, 91, 520, 25);
        Place(cab, 19, 119, 520, 25);
        SetConnection(api, "TSW5 API", false);
        SetConnection(cab, "驾驶席", false);
        Place(output, 19, 152, 520, 44);
        output.Text = "把实体手柄放到 N 或制动档，再接管。";
        reverser.Text = "同时使用实体换向器";
        Place(reverser, 19, 202, 521, 27);
        toggle.Text = "接管并切回游戏";
        toggle.Enabled = false;
        toggle.Click += delegate
        {
            if (active) { Stop("已停止桥接。"); return; }
            active = true;
            gameFocused = false;
            alignOnEntry = true;
            reverser.Enabled = false;
            toggle.Text = "停止桥接";
            output.Text = "等待游戏窗口。若未自动切换，请按 Alt+Tab。";
            Game.Focus();
        };
        Place(toggle, 19, 245, 152, 36);
        launch.Text = "启动 TSW5（API）";
        launch.Click += delegate
        {
            try { Game.Launch(); output.Text = "已请求 Steam 启动 TSW5。"; }
            catch (Exception ex) { output.Text = ex.Message; }
        };
        Place(launch, 185, 245, 172, 36);
        ApplyTheme();
        timer.Tick += async delegate { await UpdateBridge(); };
        FormClosed += delegate { active = false; timer.Stop(); };
        timer.Start();
    }

    private void Place(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
    }

    private static bool ReadNightMode()
    {
        try
        {
            using (var settings = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey))
                return settings != null && Equals(settings.GetValue("DarkMode"), 1);
        }
        catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private void SaveNightMode()
    {
        try
        {
            using (var settings = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey))
                settings.SetValue("DarkMode", nightMode.Checked ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch (System.Security.SecurityException) { output.Text = "Windows 未能保存主题设置。"; }
        catch (UnauthorizedAccessException) { output.Text = "Windows 未能保存主题设置。"; }
        catch (IOException) { output.Text = "Windows 未能保存主题设置。"; }
    }

    private void ApplyTheme()
    {
        bool dark = nightMode.Checked;
        BackColor = dark ? Color.FromArgb(27, 31, 37) : SystemColors.Control;
        ForeColor = dark ? Color.FromArgb(233, 237, 242) : SystemColors.ControlText;
        api.ForeColor = ConnectionColor(apiConnected);
        cab.ForeColor = ConnectionColor(cabConnected);
        reverser.FlatStyle = nightMode.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
        ApplyButtonTheme(toggle, dark);
        ApplyButtonTheme(launch, dark);
        ApplyWindowFrame();
    }

    private static void ApplyButtonTheme(Button button, bool dark)
    {
        button.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
        button.BackColor = dark ? Color.FromArgb(41, 49, 58) : SystemColors.Control;
        button.UseVisualStyleBackColor = !dark;
        if (dark)
        {
            button.FlatAppearance.BorderColor = Color.FromArgb(92, 106, 122);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(53, 65, 78);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(63, 79, 94);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowFrame();
    }

    private void ApplyWindowFrame()
    {
        if (!IsHandleCreated) return;
        bool dark = nightMode.Checked;
        int mode = dark ? 1 : 0;
        int caption = dark ? ColorTranslator.ToWin32(BackColor) : DwmDefaultColor;
        int text = dark ? ColorTranslator.ToWin32(ForeColor) : DwmDefaultColor;
        DwmSetWindowAttribute(Handle, DwmUseDarkMode, ref mode, sizeof(int));
        DwmSetWindowAttribute(Handle, DwmCaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(Handle, DwmTextColor, ref text, sizeof(int));
    }

    private Color ConnectionColor(bool connected)
    {
        if (nightMode.Checked)
            return connected ? Color.FromArgb(120, 222, 152) : Color.FromArgb(255, 151, 151);
        return connected ? Color.DarkGreen : Color.DarkRed;
    }

    private void SetConnection(Label label, string name, bool connected, string detail = null)
    {
        label.ForeColor = ConnectionColor(connected);
        label.Text = name + (connected ? "  已连接" : "  未连接") + (detail == null ? "" : " · " + detail);
    }

    private void Stop(string message)
    {
        active = false;
        gameFocused = false;
        powerTransitionTarget = null;
        reverser.Enabled = true;
        toggle.Text = "接管并切回游戏";
        output.Text = message;
    }

    private static string NotchName(int n)
    {
        if (n == -9) return "EB";
        if (n < 0) return "B" + (-n);
        return n == 0 ? "N" : "P" + n;
    }

    private static string TargetName(TrainProfile train, int notch)
    {
        string name = NotchName(notch);
        if (train.HasGraduatedBrake && notch < 0 && notch > -9)
            return name + " (" + (-notch * 12.5).ToString("0.#", CultureInfo.InvariantCulture) + "%)";
        return name;
    }

    private bool CanWrite(TrainProfile train, int target, int? direction)
    {
        Controller.State latest;
        if (!active || profile != train || !Controller.Read(out latest)) return false;
        int? notch = latest.Notch;
        return notch.HasValue && train.TargetNotch(notch.Value) == target &&
            (!direction.HasValue || latest.Direction == direction.Value);
    }

    private async Task ApplyPower(TrainProfile train, int target)
    {
        bool continuing = powerTransitionTarget == target;
        if (continuing && clock.ElapsedMilliseconds < nextPowerStep)
            return;

        int step = target;
        double tolerance = train.HasGraduatedBrake ? 0.006 : 0.005;
        if (target >= 0 && sentPower > target + 1)
        {
            // A manual move in the cab can lower the lever while a transition is in progress.
            int current = train.PowerNotchAtOrBelow(
                Convert.ToDouble(await Game.Get("/" + train.PowerEndpoint, "InputValue"),
                    CultureInfo.InvariantCulture));
            current = Math.Min(current, sentPower.Value);
            if (current > target + 1) step = current - 1;
        }

        bool applied = await Game.Set(train.PowerEndpoint, train.PowerValue(step), cabName,
            () => CanWrite(train, target, null), tolerance);
        bool stillSelected = CanWrite(train, target, null) && Game.IsForeground();
        powerTransitionTarget = applied && step != target ? (int?)target : null;
        if (powerTransitionTarget.HasValue)
            nextPowerStep = clock.ElapsedMilliseconds + PowerStepHoldMs;

        // If an intermediate write falls through, send the final position on the next pass.
        sentPower = applied ? (int?)step : stillSelected && step == target ? (int?)target : null;
        if (applied) alignOnEntry = false;
        if (active && (applied || stillSelected && step == target))
            output.Text = applied ? "游戏已确认主手柄档位 " + TargetName(train, step) :
                "游戏未切到该档位。请检查驾驶室联锁或再移动一次手柄。";
    }

    private async Task UpdateBridge()
    {
        if (busy) return;
        long now = clock.ElapsedMilliseconds;
        Controller.State state;
        bool connected = Controller.Read(out state);
        int? sample = connected ? state.Notch : null;
        string direction = state.Direction > 0 ? "前进" : state.Direction < 0 ? "后退" : "切（空档）";
        device.Text = !connected ? "手柄未连接" : String.Format("实体 {0}   →   目标 {1}      换向器 {2}",
            sample.HasValue ? NotchName(sample.Value) : "等待档位信号",
            sample.HasValue && profile != null ? TargetName(profile, profile.TargetNotch(sample.Value)) : "—", direction);

        if (!sample.HasValue)
        {
            pending = null;
            if (invalidSince < 0) invalidSince = now;
            if (!connected || now - invalidSince >= 700) stable = null;
            if (active && !stable.HasValue) Stop("手柄断开或档位信号丢失。请重新接管。");
        }
        else
        {
            invalidSince = -1;
            if (sample != pending) { pending = sample; pendingSince = now; }
            if (now - pendingSince >= NotchSettlingMs) stable = pending;
        }
        toggle.Enabled = active || (profile != null && stable.HasValue);

        bool focused = active && Game.IsForeground();
        if (focused != gameFocused)
        {
            int? initial = sample ?? stable;
            powerTransitionTarget = null;
            sentPower = alignOnEntry || !initial.HasValue || profile == null
                ? (int?)null : profile.TargetNotch(initial.Value);
            sentDirection = state.Direction;
            gameFocused = focused;
            if (active)
                output.Text = focused ? "游戏窗口已激活。等待对齐或下一次拨杆。" :
                    "已切离游戏。切回后再拨动手柄。";
        }

        busy = true;
        try
        {
            // Control writes already check the current cab before sending, so don't poll it twice.
            bool writePending = gameFocused && active && profile != null && sample.HasValue &&
                sample == stable && (!alignOnEntry || stable <= 0) &&
                (profile.TargetNotch(stable.Value) != sentPower ||
                    (reverser.Checked && stable == profile.ReverserInterlockNotch &&
                        state.Direction != sentDirection));
            if (now >= nextCheck && !writePending)
            {
                nextCheck = now + (active ? 800 : 650);
                string name = await Game.ReadCab();
                if (String.IsNullOrWhiteSpace(name)) name = null;
                apiConnected = name != null || await Game.HasApi();
                cabConnected = name != null;
                SetConnection(api, "TSW5 API", apiConnected);
                var detected = name == null ? null : TrainProfile.ForCab(name);
                SetConnection(cab, "驾驶席", cabConnected,
                    name == null ? null : detected == null ? "当前车型不受支持" : detected.Name);
                if (name != cabName)
                {
                    if (active) Stop(name == null ? "驾驶席连接中断。请重新接管。" : "驾驶室已切换，请重新接管。");
                    profile = null;
                    reverserPositions = null;
                    if (detected != null)
                    {
                        reverserPositions = await detected.ReverserPositions();
                        profile = detected;
                    }
                    cabName = name;
                }
            }
            var train = profile;
            if (!gameFocused || !active || train == null || !sample.HasValue || sample != stable)
                return;
            if (alignOnEntry && stable > 0)
            {
                output.Text = "请先把实体主手柄拨到 N 或制动档以对齐。";
                return;
            }
            int target = train.TargetNotch(stable.Value);
            if (target != sentPower)
                await ApplyPower(train, target);
            int reverserNotch = train.ReverserInterlockNotch;
            if (active && reverser.Checked && state.Direction != sentDirection &&
                target == reverserNotch && sentPower == reverserNotch)
            {
                int requested = state.Direction;
                double value = reverserPositions[requested + 1];
                bool applied = await Game.Set(train.ReverserEndpoint, value, cabName,
                    () => CanWrite(train, reverserNotch, requested), train.HasGraduatedBrake ? 0.011 : 0.005);
                sentDirection = applied || CanWrite(train, reverserNotch, requested) ? requested : sentDirection;
                if (active)
                    output.Text = applied ? "游戏已确认换向器档位 " + direction :
                        "游戏未切到该方向。请确认游戏主手柄位于 " + TargetName(train, reverserNotch) + "。";
            }
            else if (active && reverser.Checked && state.Direction != sentDirection && target != reverserNotch)
            {
                sentDirection = state.Direction;
                output.Text = "换向前请把主手柄放到 " + TargetName(train, reverserNotch) + "。";
            }
        }
        catch (Exception)
        {
            if (active) Stop("游戏连接中断或控制请求失败。请重新接管。");
            cabName = null;
            profile = null;
            reverserPositions = null;
            nextCheck = now + 850;
        }
        finally { busy = false; }
    }

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Controller.Start();
        using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
        using (var bridge = new Bridge { Icon = icon })
            Application.Run(bridge);
    }
}
