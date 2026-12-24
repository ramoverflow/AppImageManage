using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AppImageManage.App;

public enum RunningAppChoice
{
    CloseByApp,
    ManualClosed,
    Cancel,
}

public static class Dialogs
{
    private static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#121722"));
    private static readonly IBrush Border = new SolidColorBrush(Color.Parse("#2A3447"));
    private static readonly IBrush Fg = new SolidColorBrush(Color.Parse("#F2F5FA"));
    private static readonly IBrush FgMuted = new SolidColorBrush(Color.Parse("#B7C0CF"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#4F8CFF"));
    private static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#E5484D"));
    private static readonly IBrush WhiteBrush = new SolidColorBrush(Colors.White);

    private static Window? Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static void ShowMessage(string title, string message)
    {
        Dispatcher.UIThread.Post(() => { _ = ShowMessageAsync(title, message); });
    }

    public static async Task ShowMessageAsync(string title, string message)
    {
        var owner = Owner;
        var dialog = CreateWindow(title, 440);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Fg,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            Foreground = FgMuted,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 396,
        });
        var ok = MakeButton("确定", Accent, WhiteBrush);
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Click += (_, _) => dialog.Close();
        panel.Children.Add(ok);
        dialog.Content = panel;
        if (owner is not null) await dialog.ShowDialog(owner);
        else dialog.Show();
    }

    public static async Task<bool> ConfirmAsync(
        string title, string message, string confirmText = "确定", string cancelText = "取消", bool destructive = false)
    {
        var owner = Owner;
        var dialog = CreateWindow(title, 440);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = message, FontSize = 13, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, MaxWidth = 396 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var cancel = MakeButton(cancelText, new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        var confirm = MakeButton(confirmText, destructive ? Danger : Accent, WhiteBrush);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        var result = false;
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) => { result = true; dialog.Close(); };
        if (owner is not null) await dialog.ShowDialog(owner);
        else dialog.Show();
        return result;
    }

    /// <summary>Returns "keep", "replace" or null when cancelled.</summary>
    public static async Task<string?> ConflictAsync(string appName)
    {
        var owner = Owner;
        var dialog = CreateWindow("检测到同名应用", 480);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "已存在同名应用", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Fg });
        panel.Children.Add(new TextBlock
        {
            Text = $"系统中已经集成了一个名为“{appName}”的应用。请选择保留两者，或替换旧版本。",
            FontSize = 13, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, MaxWidth = 436,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var cancel = MakeButton("取消", new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        var keep = MakeButton("保留两者", new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        var replace = MakeButton("替换旧版本", Accent, WhiteBrush);
        buttons.Children.Add(cancel);
        buttons.Children.Add(keep);
        buttons.Children.Add(replace);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        string? result = null;
        cancel.Click += (_, _) => dialog.Close();
        keep.Click += (_, _) => { result = "keep"; dialog.Close(); };
        replace.Click += (_, _) => { result = "replace"; dialog.Close(); };
        if (owner is not null) await dialog.ShowDialog(owner);
        else dialog.Show();
        return result;
    }

    public static async Task<bool> TrustConfirmAsync(string title, string message)
    {
        var owner = Owner;
        var dialog = CreateWindow(title, 460);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = message, FontSize = 13, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, MaxWidth = 416 });
        var check = new CheckBox { Content = "我已验证这些应用的来源", Foreground = Fg, FontSize = 13 };
        panel.Children.Add(check);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var cancel = MakeButton("取消", new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        var proceed = MakeButton("继续", Accent, WhiteBrush);
        proceed.IsEnabled = false;
        check.IsCheckedChanged += (_, _) => proceed.IsEnabled = check.IsChecked == true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(proceed);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        var result = false;
        cancel.Click += (_, _) => dialog.Close();
        proceed.Click += (_, _) => { result = true; dialog.Close(); };
        if (owner is not null) await dialog.ShowDialog(owner);
        else dialog.Show();
        return result;
    }

    public static async Task<RunningAppChoice> RunningAppChoiceAsync(string appName, string? hint, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return RunningAppChoice.Cancel;

        var choice = RunningAppChoice.Cancel;
        var dialog = CreateWindow("应用正在运行", 580);
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = "更新已下载完成，但应用正在运行",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Fg,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"“{appName}”的更新已经下载完成，需要先关闭该应用才能安装更新。\n你可以手动关闭应用后继续，也可以让 AppImageManage 关闭应用后再安装。",
            FontSize = 13,
            Foreground = FgMuted,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 536,
        });
        if (!string.IsNullOrEmpty(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#F5A524")),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 536,
            });
        }
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = MakeButton("取消更新", new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        cancel.Margin = new Thickness(0, 0, 8, 6);
        var manual = MakeButton("我已手动关闭，继续", new SolidColorBrush(Color.Parse("#232C3D")), Fg);
        manual.Margin = new Thickness(0, 0, 8, 6);
        var closeByApp = MakeButton("由本应用关闭并继续", Accent, WhiteBrush);
        closeByApp.Margin = new Thickness(0, 0, 0, 6);
        cancel.Click += (_, _) => { choice = RunningAppChoice.Cancel; dialog.Close(); };
        manual.Click += (_, _) => { choice = RunningAppChoice.ManualClosed; dialog.Close(); };
        closeByApp.Click += (_, _) => { choice = RunningAppChoice.CloseByApp; dialog.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(manual);
        buttons.Children.Add(closeByApp);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        using var registration = ct.Register(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                choice = RunningAppChoice.Cancel;
                try { dialog.Close(); } catch { /* ignored */ }
            });
        });

        var owner = Owner;
        if (owner is not null) await dialog.ShowDialog(owner);
        else dialog.Show();
        return choice;
    }

    private static Window CreateWindow(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        CanResize = false,
        ShowInTaskbar = false,
        Background = Bg,
    };

    private static Button MakeButton(string text, IBrush background, IBrush foreground) => new()
    {
        Content = text,
        Background = background,
        Foreground = foreground,
        Padding = new Thickness(16, 8),
        CornerRadius = new CornerRadius(8),
        FontSize = 13,
        MinWidth = 84,
        HorizontalContentAlignment = HorizontalAlignment.Center,
    };
}
