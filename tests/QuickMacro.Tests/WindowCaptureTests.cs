using System.Windows.Forms;
using System.Drawing;
using QuickMacro.Models;
using QuickMacro.Services;
using Xunit;

namespace QuickMacro.Tests;

public class WindowCaptureTests
{
    private static readonly Rectangle Area = new(0, 40, 1000, 800);

    [Fact]
    public void SnappedWindowsExcludeBackgroundAndRespectWorkArea()
    {
        var items = WindowActionService.VisibleLayout(Area, [
            (new LauncherEntry { TargetPath = "left.exe" }, new Rectangle(-8, 0, 508, 840)),
            (new LauncherEntry { TargetPath = "right.exe" }, new Rectangle(500, 40, 500, 800)),
            (new LauncherEntry { TargetPath = "background.exe" }, Area)]);
        Assert.Equal(2, items.Count);
        Assert.Equal((50, 0, 50, 100), (items[0].X, items[0].Y, items[0].Width, items[0].Height));
        Assert.Equal("left.exe", items[1].Target!.TargetPath);
    }

    [Fact]
    public void PreservesTwoWindowsAndExactEdgesAcrossSaveAndReload()
    {
        var front = new Rectangle(113, 127, 539, 401);
        var items = WindowActionService.VisibleLayout(Area, [
            (new LauncherEntry { TargetPath = "other.exe" }, new Rectangle(1000, 0, 800, 800)),
            (new LauncherEntry { TargetPath = "App.exe" }, front),
            (new LauncherEntry { TargetPath = "app.exe" }, Area)]);
        Assert.Equal(2, items.Count);
        items[1].LiveWindow = new IntPtr(123);
        var json = System.Text.Json.JsonSerializer.Serialize(items);
        Assert.DoesNotContain("LiveWindow", json);
        var saved = System.Text.Json.JsonSerializer.Deserialize<List<WorkspaceItem>>(json)![1];
        Assert.Equal(front, saved.UneditedCapture()!.Bounds(Area)!.Value);
        saved.X++;
        Assert.Null(saved.UneditedCapture());
    }

    [Fact]
    public async Task NativeCaptureIgnoresHiddenMinimizedAndToolWindowsAndRestoresBounds()
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var area = Screen.PrimaryScreen!.WorkingArea;
                using var app = new Form { Text = "Test document", StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(area.Left + 37, area.Top + 53, 413, 289) };
                using var hidden = new Form { Text = "Hidden" };
                using var minimized = new Form { Text = "Minimized", WindowState = FormWindowState.Minimized };
                using var tool = new Form { Text = "Tool", FormBorderStyle = FormBorderStyle.FixedToolWindow };
                app.Show();
                minimized.Show();
                tool.Show();
                Application.DoEvents();
                var handles = new HashSet<IntPtr> { app.Handle, hidden.Handle, minimized.Handle, tool.Handle };
                var item = Assert.Single(WindowActionService.CaptureWindows(handles));
                Assert.Equal(app.Handle, item.LiveWindow);
                Assert.DoesNotContain("Test document", System.Text.Json.JsonSerializer.Serialize(item));
                var original = app.Bounds;
                app.Left += 85;
                Assert.Null(WindowActionService.PlaceWindow(app.Handle, item.X, item.Y, item.Width, item.Height, item.UneditedCapture()));
                Application.DoEvents();
                Assert.Equal(original, app.Bounds);
                done.SetResult(true);
            }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
