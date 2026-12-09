using AcademicSentinel.Client.Services.SAC.DetectionService;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class ClipboardTests
{
    [Theory]
    [InlineData(0xA2, 0x43)]
    [InlineData(0xA3, 0x43)]
    [InlineData(0x11, 0x43)]
    [InlineData(0xA2, 0x56)]
    [InlineData(0xA3, 0x56)]
    public async Task Rapid_shortcuts_are_detected_individually_without_polling(int control, int action)
    {
        using var hook = new KeyboardHookService();
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        void Detected() { if (Interlocked.Increment(ref count) == 3) all.TrySetResult(); }
        hook.CopyCombinationDetected += Detected;
        hook.PasteCombinationDetected += Detected;
        for (int i = 0; i < 3; i++)
        {
            hook.ProcessKeyMessage(0x100, control);
            hook.ProcessKeyMessage(0x100, action);
            hook.ProcessKeyMessage(0x101, action);
            hook.ProcessKeyMessage(0x101, control);
        }
        await all.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Plain_c_and_v_after_control_release_do_not_emit_shortcuts()
    {
        using var hook = new KeyboardHookService(); int count = 0;
        hook.CopyCombinationDetected += () => Interlocked.Increment(ref count);
        hook.PasteCombinationDetected += () => Interlocked.Increment(ref count);
        hook.ProcessKeyMessage(0x100, 0xA2); hook.ProcessKeyMessage(0x101, 0xA2);
        hook.ProcessKeyMessage(0x100, 0x43); hook.ProcessKeyMessage(0x100, 0x56);
        await Task.Delay(100);
        Assert.Equal(0, count);
    }
}
