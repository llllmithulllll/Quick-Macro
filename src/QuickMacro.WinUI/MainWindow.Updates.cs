using Microsoft.UI.Xaml.Controls;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow
{
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    private void AddUpdateCheck(StackPanel panel)
    {
        var current = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
        var status = new TextBlock { Text = $"Installed version {current}", TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        var check = new Button { Content = "Check for updates" };
        var open = new Button { Content = "View releases", Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            open.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            status.Text = "Checking GitHub for a stable release…";
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/llllmithulllll/Quick-Macro/releases/latest");
                request.Headers.UserAgent.ParseAdd("QuickMacro-UpdateCheck/1.0");
                using var response = await UpdateClient.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    status.Text = "No stable release found. You can browse beta builds on GitHub.";
                    return;
                }
                response.EnsureSuccessStatusCode();
                using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string? tag = result.RootElement.GetProperty("tag_name").GetString();
                if (!Version.TryParse(tag?.TrimStart('v'), out var available) ||
                    !Version.TryParse(current.Split('-')[0], out var installed))
                    status.Text = $"Installed {current}. Latest stable release {tag}.";
                else
                    status.Text = available > installed || (available == installed && current.Contains('-'))
                        ? $"Update available: {tag} (installed {current})."
                        : $"No newer stable release found. Installed {current}.";
            }
            catch (Exception ex) { status.Text = $"Update check failed. {ex.Message}"; }
            finally { check.IsEnabled = true; open.Visibility = Microsoft.UI.Xaml.Visibility.Visible; }
        };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://github.com/llllmithulllll/Quick-Macro/releases") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        panel.Children.Add(status);
        panel.Children.Add(check);
        panel.Children.Add(open);
    }
}
