using System.Runtime.InteropServices;
using PatternHawk.Desktop.Platform;

namespace PatternHawk.Tests.Desktop;

public sealed class GlobalHotkeysTests
{
    [Fact]
    public void Keys_map_to_transport_buttons()
    {
        Assert.Equal([MediaButton.PlayPause, MediaButton.Stop, MediaButton.Previous, MediaButton.Next],
            Enumerable.Range(1, 4).Select(i => GlobalHotkeys.ButtonFor(i)!.Value));
        Assert.Null(GlobalHotkeys.ButtonFor(5));
    }

    [Fact]
    public void Windows_keys_are_taken_and_let_go()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var keys = new WindowsGlobalHotkeys())
            Assert.InRange(keys.Registered, 0, GlobalHotkeys.Count);
        // Let go: a second set can take the same keys.
        using var again = new WindowsGlobalHotkeys();
        using var third = new WindowsGlobalHotkeys(); // the keys are held by "again" now
        Assert.Equal(0, third.Registered);
    }

    /// <summary>Presses Ctrl+Alt+Home for real: only when PATTERNHAWK_HOTKEY_TESTS is set, as it types on the desktop.</summary>
    [Fact]
    public async Task Windows_keys_answer_a_real_key_press()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("PATTERNHAWK_HOTKEY_TESTS") is null) return;
        using var keys = new WindowsGlobalHotkeys();
        Assert.Equal(GlobalHotkeys.Count, keys.Registered);
        var pressed = new TaskCompletionSource<MediaButton>();
        keys.Pressed += (_, b) => pressed.TrySetResult(b);

        ushort[] chord = [0x11, 0x12, 0x24]; // Ctrl, Alt, Home
        var inputs = chord.Select(k => Key(k, up: false)).Concat(chord.Reverse().Select(k => Key(k, up: true))).ToArray();
        Assert.Equal((uint)inputs.Length, SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()));
        Assert.Equal(MediaButton.PlayPause, await pressed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static Input Key(ushort vk, bool up) => new() { Type = 1, Ki = new KeyInput { Vk = vk, Flags = up ? 2u : 0u } };

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyInput Ki;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
