using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using BabyKeyboard.Core;

namespace BabyKeyboard.App;

internal readonly record struct InputSignal(int VirtualKey, int X = 0, int Y = 0, bool Click = false,
    SoundPreset Sound = SoundPreset.Crystal, string? Speech = null, bool LearningModeToggle = false);
internal sealed record InputSnapshot(UnlockPhase Phase, double Progress, int HeldCount,
    SoundPreset Sound = SoundPreset.Crystal, long SoundRevision = 0, bool EscapeHeld = false,
    bool MouseEscapeHeld = false, double MouseEscapeProgress = 0, bool LearningMode = false);

internal sealed class InputInterceptor : IDisposable
{
    private readonly Channel<InputSignal> signals = Channel.CreateBounded<InputSignal>(
        new BoundedChannelOptions(128) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly ManualResetEventSlim ready = new(false);
    private readonly Native.HookProc keyboardCallback, mouseCallback;
    private readonly HashSet<PointerButton> inheritedButtons = [];
    private Thread? thread;
    private uint threadId;
    private nint keyboardHook, mouseHook;
    private UnlockController controller = new();
    private InputSnapshot snapshot = new(UnlockPhase.Playing, 0, 0);
    private Exception? error;
    private long pulse = Stopwatch.GetTimestamp();
    private bool completeNotified;
    private bool mouseEscapeHeld;
    private bool mouseEscapeTriggered;
    private double mouseEscapeStartedAt;
    private int stopping;
    private SoundPreset selectedSound;
    private long soundRevision;
    private bool learningMode;
    internal bool SimulateMouseHookFailure { get; init; }
    public event Action? Unlocked;
    public event Action<Exception>? Failed;

    public InputInterceptor()
    {
        keyboardCallback = Keyboard;
        mouseCallback = Mouse;
    }

    public InputSnapshot Snapshot => Volatile.Read(ref snapshot);
    public long LastPulse => Interlocked.Read(ref pulse);
    public bool TryRead(out InputSignal signal) => signals.Reader.TryRead(out signal);
    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Input protection" };
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("输入保护启动超时。");
        if (error is not null) throw new InvalidOperationException("未能启动键鼠保护。", error);
    }

    private void Run()
    {
        nuint timer = 0;
        try
        {
            threadId = Native.GetCurrentThreadId();
            Native.PeekMessage(out _, 0, 0, 0, 0);
            List<int> held = [];
            // GetAsyncKeyState is useful only before suppression; suppressed downs never update its state.
            for (int vk = 8; vk < 255; vk++)
                if (vk is not (0x10 or 0x11 or 0x12) && Native.GetAsyncKeyState(vk) < 0) held.Add(vk);
            bool swapped = Native.GetSystemMetrics(23) != 0;
            foreach (var (vk, button) in new[] { (1, swapped ? PointerButton.Right : PointerButton.Left),
                (2, swapped ? PointerButton.Left : PointerButton.Right),
                (4, PointerButton.Middle), (5, PointerButton.Back), (6, PointerButton.Forward) })
                if (Native.GetAsyncKeyState(vk) < 0) inheritedButtons.Add(button);
            controller = new UnlockController(held, inheritedButtons);
            keyboardHook = Native.SetWindowsHookEx(Native.WhKeyboardLl, keyboardCallback, Native.GetModuleHandle(null), 0);
            if (keyboardHook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (SimulateMouseHookFailure) throw new InvalidOperationException("测试：鼠标钩子安装失败。");
            mouseHook = Native.SetWindowsHookEx(Native.WhMouseLl, mouseCallback, Native.GetModuleHandle(null), 0);
            if (mouseHook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            timer = Native.SetTimer(0, 0, 16, 0);
            if (timer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Update();
            ready.Set();
            if (Volatile.Read(ref stopping) != 0) return;
            int result;
            while ((result = Native.GetMessage(out var message, 0, 0, 0)) > 0)
            {
                if (message.Id == 0x8021) Thread.Sleep(Timeout.Infinite);
                Update();
                Native.TranslateMessage(ref message);
                Native.DispatchMessage(ref message);
            }
            if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            error = ex;
            Failed?.Invoke(ex);
        }
        finally
        {
            if (keyboardHook != 0) Native.UnhookWindowsHookEx(keyboardHook);
            if (mouseHook != 0) Native.UnhookWindowsHookEx(mouseHook);
            keyboardHook = mouseHook = 0;
            if (timer != 0) Native.KillTimer(0, timer);
            ready.Set();
        }
    }

    private void Update()
    {
        Interlocked.Exchange(ref pulse, Stopwatch.GetTimestamp());
        double now = Now;
        controller.Tick(now);
        double mouseProgress = mouseEscapeHeld
            ? Math.Clamp((now - mouseEscapeStartedAt) / UnlockController.HoldMilliseconds, 0, 1)
            : 0;
        Volatile.Write(ref snapshot, new(controller.Phase, controller.Progress(now), controller.HeldCount,
            selectedSound, soundRevision, controller.EscapeHeld, mouseEscapeHeld, mouseProgress, learningMode));
        if (mouseEscapeHeld && !mouseEscapeTriggered && now - mouseEscapeStartedAt >= UnlockController.HoldMilliseconds)
        {
            mouseEscapeTriggered = true;
            Unlocked?.Invoke();
        }
        if (controller.Phase == UnlockPhase.Complete && !completeNotified)
        {
            completeNotified = true;
            Unlocked?.Invoke();
        }
    }

    private nint Keyboard(int code, nint wParam, nint lParam)
    {
        if (code < 0) return Native.CallNextHookEx(0, code, wParam, lParam);
        try
        {
            var data = Marshal.PtrToStructure<Native.KeyboardData>(lParam);
            var key = new PhysicalKey((int)data.Vk, (int)data.Scan, (data.Flags & 1) != 0);
            bool inherited = controller.IsInheritedKey(key);
            int message = (int)wParam;
            if (message is Native.WmKeyDown or Native.WmSysKeyDown)
            {
                if (controller.KeyDown(key, Now))
                {
                    bool modeToggle = LearningToggleKey.IsNumpadZero(key);
                    if (modeToggle) learningMode = !learningMode;
                    var choice = SoundPresets.FromNumpad(key);
                    if (choice is { } sound) { selectedSound = sound; soundRevision++; }
                    // Selection and mode are durable in the snapshot even if visual events are dropped.
                    int labelKey = choice is { } digit ? 0x61 + (int)digit : key.VirtualKey;
                    string? speech = learningMode && !modeToggle ? LearningPrompts.ForKey(key) : null;
                    signals.Writer.TryWrite(new(labelKey, Sound: selectedSound, Speech: speech, LearningModeToggle: modeToggle));
                }
            }
            else if (message is Native.WmKeyUp or Native.WmSysKeyUp)
                controller.KeyUp(key, Now);
            Update();
            // Balance a down event that Windows received before protection was installed.
            if (inherited && message is Native.WmKeyUp or Native.WmSysKeyUp)
                return Native.CallNextHookEx(0, code, wParam, lParam);
        }
        catch (Exception ex) { Fail(ex); }
        return 1;
    }

    private nint Mouse(int code, nint wParam, nint lParam)
    {
        if (code < 0 || (int)wParam == 0x200) return Native.CallNextHookEx(0, code, wParam, lParam);
        try
        {
            var data = Marshal.PtrToStructure<Native.MouseData>(lParam);
            int message = (int)wParam;
            PointerButton? button = message switch
            {
                0x201 or 0x202 => PointerButton.Left, 0x204 or 0x205 => PointerButton.Right,
                0x207 or 0x208 => PointerButton.Middle,
                0x20B or 0x20C => (data.Data >> 16) == 1 ? PointerButton.Back : PointerButton.Forward,
                _ => null
            };
            if (button is { } b)
            {
                bool down = message is 0x201 or 0x204 or 0x207 or 0x20B;
                if (down)
                {
                    if (b == PointerButton.Left && IsEscapePanelPoint(data.Position))
                    {
                        mouseEscapeHeld = true;
                        mouseEscapeTriggered = false;
                        mouseEscapeStartedAt = Now;
                    }
                    if (controller.ButtonDown(b, Now))
                        signals.Writer.TryWrite(new(0, data.Position.X, data.Position.Y, true, selectedSound));
                }
                else
                {
                    // A release can arrive between two timer ticks. Check the elapsed hold here
                    // as well so releasing at (or just after) three seconds still exits.
                    if (b == PointerButton.Left && mouseEscapeHeld &&
                        Now - mouseEscapeStartedAt >= UnlockController.HoldMilliseconds && !mouseEscapeTriggered)
                    {
                        mouseEscapeTriggered = true;
                        Unlocked?.Invoke();
                    }
                    if (b == PointerButton.Left) mouseEscapeHeld = false;
                    bool inherited = inheritedButtons.Remove(b);
                    controller.ButtonUp(b, Now);
                    Update();
                    if (inherited) return Native.CallNextHookEx(0, code, wParam, lParam);
                }
            }
            Update();
        }
        catch (Exception ex) { Fail(ex); }
        return 1;
    }

    private static bool IsEscapePanelPoint(Native.Point point)
    {
        // The Esc help pill is rendered in the lower-right portion of every protected monitor.
        // Keep the hit area forgiving so DPI scaling and different window sizes do not make the
        // emergency mouse exit hard to find.
        foreach (var monitor in Native.Monitors())
        {
            var r = monitor.Bounds;
            if (point.X >= r.Left + r.Width * 0.56 && point.X < r.Right &&
                point.Y >= r.Top + r.Height * 0.76 && point.Y < r.Bottom)
                return true;
        }
        return false;
    }

    private void Fail(Exception ex)
    {
        if (Interlocked.Exchange(ref stopping, 1) != 0) return;
        Failed?.Invoke(ex);
        Native.PostThreadMessage(threadId, Native.WmQuit, 0, 0);
    }

    public bool Stop()
    {
        Interlocked.Exchange(ref stopping, 1);
        if (thread is null || !thread.IsAlive) return true;
        Native.PostThreadMessage(threadId, Native.WmQuit, 0, 0);
        return thread.Join(TimeSpan.FromSeconds(2));
    }

    internal void SimulateHang() => Native.PostThreadMessage(threadId, 0x8021, 0, 0);

    public void Dispose()
    {
        if (!Stop()) Environment.Exit(5); // OS tears down hooks; guardian restores the cursor.
        ready.Dispose();
    }
}
