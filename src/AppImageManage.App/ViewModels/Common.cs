using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core;
using AppImageManage.Core.Models;
using AppImageManage.Core.Provider;
using AppImageManage.Core.Update;

namespace AppImageManage.App.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
}

public sealed class ManagerOption
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public Type? ManagerType { get; init; }
    public override string ToString() => Label;
}

public partial class FormFieldViewModel : ObservableObject
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public string Placeholder { get; init; } = "";
    public bool IsBool { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsTextField => !IsBool;
    public bool IsBoolField => IsBool;
    public bool IsEditable => !IsReadOnly;

    [ObservableProperty] private string _value = "";
    [ObservableProperty] private bool _boolValue;

    public FormFieldViewModel(string key, string label, string placeholder, bool isBool, bool isReadOnly, string raw)
    {
        Key = key;
        Label = label;
        Placeholder = placeholder;
        IsBool = isBool;
        IsReadOnly = isReadOnly;
        if (isBool)
        {
            var lower = (raw ?? "").Trim().ToLowerInvariant();
            BoolValue = lower is "1" or "true" or "yes" or "on";
        }
        else
        {
            Value = raw ?? "";
        }
    }
}

public partial class EnvVarViewModel : ObservableObject
{
    [ObservableProperty] private string _key = "";
    [ObservableProperty] private string _value = "";
}

public partial class AppItemViewModel : ObservableObject
{
    public AppImageElement Element { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(NoIcon))]
    private Bitmap? _icon;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _metaText = "";
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private string _letter = "?";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isBusy;

    public bool HasIcon => Icon is not null;
    public bool NoIcon => Icon is null;
    public bool HasUpdate => UpdateAvailable;
    public bool IsInstalled => Element.InstalledStatus == InstalledStatus.Installed;
    public bool IsNotInstalled => !IsInstalled;

    public AppItemViewModel(AppImageElement element)
    {
        Element = element;
        Refresh();
    }

    public void Refresh()
    {
        Name = string.IsNullOrEmpty(Element.Name) ? Path.GetFileNameWithoutExtension(Element.FilePath) : Element.Name;
        Description = string.IsNullOrEmpty(Element.Description) ? Element.FilePath : Element.Description;
        var version = string.IsNullOrEmpty(Element.Version) ? null : Element.Version;
        var size = UiFormat.Size(Element.Size);
        MetaText = version is null ? size : $"{version} · {size}";
        PathText = Element.FilePath;
        Letter = UiFormat.Initial(Name);
    }

    public void ReplaceElement(AppImageElement element)
    {
        Element = element;
        Refresh();
        UpdateAvailable = false;
    }

    public void SetUpdateAvailable(bool available)
    {
        UpdateAvailable = available;
        StatusText = available ? "有可用更新" : "";
    }

    public void LoadIcon(AppImageProvider provider)
    {
        var element = Element;
        Task.Run(() =>
        {
            string? path = null;
            try
            {
                path = provider.GetIconPath(element);
            }
            catch (Exception ex)
            {
                Core.Services.Log.Debug("GetIconPath failed: " + ex.Message);
            }
            if (string.IsNullOrEmpty(path)) return;
            Dispatcher.UIThread.Post(() =>
            {
                var bmp = IconService.Load(path);
                if (bmp is not null) Icon = bmp;
            });
        });
    }
}
