using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuickMacro.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow
{
    private void AddUpdateCheck(StackPanel panel)
    {
        var current = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
        var installed = File.Exists(Path.Combine(AppContext.BaseDirectory, "QuickMacro.installed"));
        var service = new UpdateService();
        var status = new TextBlock { Text = $"Installed version {current}", TextWrapping = TextWrapping.Wrap };
        var bar = new ProgressBar { Maximum = 100, Visibility = Visibility.Collapsed };
        var check = new Button { Content = "Check for updates" };
        var update = new Button { Content = "Update and restart", Visibility = Visibility.Collapsed };
        var open = new Button { Content = "View releases" };
        UpdateService.Package? package = null;
        CancellationTokenSource? active = null;
        panel.Unloaded += (_, _) => active?.Cancel();

        check.Click += async (_, _) =>
        {
            if (active is not null) { active.Cancel(); return; }
            using var operation = new CancellationTokenSource();
            active = operation;
            check.Content = "Cancel";
            update.Visibility = Visibility.Collapsed;
            status.Text = "Checking GitHub…";
            try
            {
                package = await service.CheckAsync(current, operation.Token);
                if (package is null) status.Text = $"No newer compatible installer found. Installed {current}.";
                else if (!installed) status.Text = $"Version {package.Version} available. Portable copies use the ZIP on GitHub.";
                else
                {
                    status.Text = $"Version {package.Version} available ({package.Size / 1048576d:F1} MB). QuickMacro will close and reopen. Your settings and workspaces stay in place.";
                    update.Visibility = Visibility.Visible;
                }
            }
            catch (OperationCanceledException) { status.Text = operation.IsCancellationRequested ? "Check cancelled." : "Check timed out."; }
            catch (Exception ex) { status.Text = $"Update check failed. {ex.Message}"; }
            finally { active = null; check.Content = "Check for updates"; }
        };

        update.Click += async (_, _) =>
        {
            if (!installed || package is null || active is not null) return;
            using var operation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            active = operation;
            check.Content = "Cancel download";
            update.IsEnabled = false;
            bar.Value = 0;
            bar.Visibility = Visibility.Visible;
            status.Text = $"Downloading {package.Version}…";
            var progress = new Progress<int>(percent =>
            {
                if (active != operation) return;
                bar.Value = percent;
                status.Text = $"Downloading {package.Version} · {percent}%";
            });
            string? path = null;
            try
            {
                path = await service.DownloadAsync(package, progress, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                if (_exiting) return;
                var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
                foreach (var arg in new[] { "/SILENT", "/NORESTART", "/NORESTARTAPPLICATIONS", "/QMUPDATE=1",
                    "/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) })
                    start.ArgumentList.Add(arg);
                using var installer = Process.Start(start) ?? throw new IOException("Could not start setup.");
                path = null;
                ExitApplication();
            }
            catch (OperationCanceledException) { status.Text = "Download cancelled or timed out. No changes made."; }
            catch (Exception ex) { status.Text = $"Update failed. {ex.Message}"; }
            finally
            {
                if (path is not null) UpdateService.RemoveDownload(path);
                active = null;
                check.Content = "Check for updates";
                update.IsEnabled = true;
                bar.Visibility = Visibility.Collapsed;
            }
        };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(UpdateService.Releases) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        panel.Children.Add(update);
        panel.Children.Add(check);
        panel.Children.Add(open);
    }
}
