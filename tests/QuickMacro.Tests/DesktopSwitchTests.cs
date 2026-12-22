using QuickMacro.Services;
using Xunit;

namespace QuickMacro.Tests;

public class DesktopSwitchTests
{
    [Fact]
    public async Task WaitsForReleaseAndStableDesktopEvenWhenSwitchIsSlow()
    {
        var old = Guid.NewGuid();
        var next = Guid.NewGuid();
        var readings = new Queue<Guid?>([old, old, old, old, null, next, old, next, next]);
        int held = 5, sends = 0;
        var result = await WindowActionService.SwitchDesktopAsync(() => held-- > 0,
            readings.Dequeue, () => { Assert.True(held < 0); sends++; return true; }, _ => Task.CompletedTask);
        Assert.Equal(next, result.Desktop);
        Assert.Null(result.Error);
        Assert.Empty(readings);
        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData(true, true, true, 0)]
    [InlineData(false, false, true, 0)]
    [InlineData(false, true, false, 1)]
    [InlineData(false, true, true, 1)]
    public async Task StopsOnHeldKeysUnknownDesktopBlockedInputOrNoChange(bool held, bool known, bool accepted, int expected)
    {
        var old = Guid.NewGuid();
        int sends = 0;
        var result = await WindowActionService.SwitchDesktopAsync(() => held, () => known ? old : null,
            () => { sends++; return accepted; }, _ => Task.CompletedTask);
        Assert.Null(result.Desktop);
        Assert.NotNull(result.Error);
        Assert.Equal(expected, sends);
    }

    [Fact]
    public void InputMatchesNativeSize() => Assert.Equal(IntPtr.Size == 8 ? 40 : 28,
        System.Runtime.InteropServices.Marshal.SizeOf<WindowActionService.DesktopInput>());
}
