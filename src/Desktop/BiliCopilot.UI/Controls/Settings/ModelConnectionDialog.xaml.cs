// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AI;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>编辑单个模型服务。凭据只从输入框交给本次保存操作。</summary>
public sealed partial class ModelConnectionDialog : ContentDialog
{
    private static readonly ChatFormat[] Formats = [ChatFormat.OpenAI, ChatFormat.Anthropic, ChatFormat.Gemini];
    private static readonly ModelProtocol[] Presets = Enum.GetValues<ModelProtocol>().Where(p => ModelEndpoints.Format(p) == ChatFormat.OpenAI).ToArray();
    private readonly ModelWorkspace _workspace;
    private readonly ModelConnection? _connection;
    private readonly bool _ready;
    private ModelProtocol _selected;
    private CancellationTokenSource? _pending;
    private string? _iconData;
    private ImageSource? _customIcon;
    private string _suggestedSite = string.Empty;

    internal ModelConnectionDialog(ModelWorkspace workspace, ModelConnection? connection)
    {
        _workspace = workspace;
        _connection = connection;
        _selected = connection?.Protocol ?? ModelProtocol.OpenAI;
        InitializeComponent();
        DisplayName.TextChanged += (_, _) => IconInitial.Text = ProviderAppearance.GetInitial(DisplayName.Text);
        Endpoint.TextChanged += (_, _) =>
        {
            RefreshIcon();
            if (IconPicker.IsChecked == true && IconWebsite.Text == _suggestedSite)
            {
                SuggestWebsite();
            }
        };
        Protocol.ItemsSource = Presets.Select(ProtocolName).ToArray();
        Protocol.SelectedIndex = Math.Max(0, Array.IndexOf(Presets, _selected));
        FormatPicker.SelectedIndex = Array.IndexOf(Formats, ModelEndpoints.Format(_selected));
        ShowProtocol(_selected);
        if (connection is not null)
        {
            Title = GetLocalizedString(StringNames.ModelSettingsEdit);
            Hint.Text = GetLocalizedString(StringNames.ModelSettingsLocked);
            DisplayName.Text = connection.Name;
            Endpoint.Text = connection.Endpoint;
            Endpoint.IsReadOnly = true;
            FormatPicker.IsEnabled = Protocol.IsEnabled = false;
            if (connection.HasKey)
            {
                KeyBox.PlaceholderText = GetLocalizedString(StringNames.ModelSettingsKeySaved);
            }
        }

        // WinUI can skip TextChanged for values assigned before the dialog loads.
        IconInitial.Text = ProviderAppearance.GetInitial(DisplayName.Text);
        RefreshIcon();
        _ready = true;
    }

    internal ModelState? SavedState { get; private set; }

    internal bool Discovered { get; private set; }

    internal static string ProtocolName(ModelProtocol value)
        => value switch
        {
            ModelProtocol.OpenAI => GetLocalizedString(StringNames.ModelSettingsOpenAI),
            ModelProtocol.AzureOpenAI => "Azure OpenAI",
            ModelProtocol.Anthropic => "Anthropic Messages",
            ModelProtocol.Gemini => "Gemini GenerateContent",
            _ => value.ToString(),
        };

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _connection is not null || FormatPicker.SelectedIndex < 0)
        {
            return;
        }

        ShowProtocol(Formats[FormatPicker.SelectedIndex] switch
        {
            ChatFormat.Anthropic => ModelProtocol.Anthropic,
            ChatFormat.Gemini => ModelProtocol.Gemini,
            ChatFormat.OpenAI => Presets[Math.Max(0, Protocol.SelectedIndex)],
            _ => throw new InvalidOperationException(),
        });
    }

    private void OnProtocolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && _connection is null && Protocol.SelectedIndex >= 0 && ModelEndpoints.Format(_selected) == ChatFormat.OpenAI)
        {
            ShowProtocol(Presets[Protocol.SelectedIndex]);
        }
    }

    private void ShowProtocol(ModelProtocol protocol)
    {
        var showPresets = ModelEndpoints.Format(protocol) == ChatFormat.OpenAI;
        Protocol.Visibility = showPresets ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(DisplayName, showPresets ? 1 : 0);
        Grid.SetColumnSpan(DisplayName, showPresets ? 1 : 2);
        if (_ready && _selected == protocol)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DisplayName.Text) || DisplayName.Text == ProtocolName(_selected))
        {
            DisplayName.Text = ProtocolName(protocol);
        }

        _selected = protocol;
        Endpoint.Text = ModelEndpoints.Default(protocol);
        KeyBox.Password = string.Empty;
        KeyBox.PlaceholderText = protocol == ModelProtocol.OpenRouter
            ? GetLocalizedString(StringNames.ModelSettingsOpenRouterPublic)
            : string.Empty;
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_connection?.IconData is { Length: > 0 } data)
        {
            var image = await ModelIconImage.DecodeAsync(data);
            if (_iconData is null)
            {
                _customIcon = image;
                RefreshIcon();
            }
        }
    }

    private void RefreshIcon()
    {
        var image = _customIcon ?? ProviderAppearance.GetBrand(Endpoint.Text.Trim());
        IconPreview.Source = image;
        IconPlate.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        IconInitial.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnIconPickerClick(object sender, RoutedEventArgs args)
    {
        if (IconPicker.IsChecked != true)
        {
            CloseIconEditor();
            return;
        }

        SuggestWebsite();
        ResetIcon.IsEnabled = !string.IsNullOrEmpty(_iconData ?? _connection?.IconData);
        IconEditor.Visibility = Visibility.Visible;
        ChooseIcon.Focus(FocusState.Programmatic);
    }

    private void SuggestWebsite()
    {
        _suggestedSite = Uri.TryCreate(Endpoint.Text.Trim(), UriKind.Absolute, out var root)
            && root.UserInfo.Length == 0 && root.Scheme is "https" or "http"
            ? root.GetLeftPart(UriPartial.Authority)
            : string.Empty;
        IconWebsite.Text = _suggestedSite;
    }

    private void OnCloseIconEditor(object sender, RoutedEventArgs args) => CloseIconEditor();

    private void CloseIconEditor()
    {
        _pending?.Cancel();
        IconPicker.IsChecked = false;
        IconEditor.Visibility = IconError.Visibility = Visibility.Collapsed;
        IconUrl.Text = IconWebsite.Text = string.Empty;
        IconPicker.Focus(FocusState.Programmatic);
    }

    private void OnResetIcon(object sender, RoutedEventArgs args)
    {
        _iconData = string.Empty;
        _customIcon = null;
        RefreshIcon();
        CloseIconEditor();
    }

    private async void OnIconEditorKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CloseIconEditor();
        }
        else if (args.Key == VirtualKey.Enter && (IconUrl.FocusState != FocusState.Unfocused || IconWebsite.FocusState != FocusState.Unfocused))
        {
            args.Handled = true;
            await LoadIconAsync(IconUrl.FocusState != FocusState.Unfocused ? IconUrl : IconWebsite);
        }
    }

    private async void OnChooseIcon(object sender, RoutedEventArgs args) => await LoadIconAsync(null);

    private async void OnUseImage(object sender, RoutedEventArgs args) => await LoadIconAsync(IconUrl);

    private async void OnFetchIcon(object sender, RoutedEventArgs args) => await LoadIconAsync(IconWebsite);

    private async Task LoadIconAsync(TextBox? address)
    {
        if (_pending is not null)
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_workspace.Lifetime);
        _pending = cancellation;
        SetBusy(true, icon: true);
        IconError.Visibility = Visibility.Collapsed;
        try
        {
            string data;
            if (address is null)
            {
                var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".ico", ".webp", ".gif", ".bmp", ".svg" })
                {
                    picker.FileTypeFilter.Add(extension);
                }

                var file = await picker.PickSingleFileAsync();
                if (file is null || cancellation.IsCancellationRequested)
                {
                    return;
                }

                data = await ModelIconImage.FromFileAsync(file.Path, cancellation.Token);
            }
            else
            {
                data = await ModelIconImage.FromUrlAsync(address.Text.Trim(), address == IconWebsite, cancellation.Token);
            }

            var image = await ModelIconImage.DecodeAsync(data) ?? throw new InvalidDataException();
            if (!cancellation.IsCancellationRequested)
            {
                _iconData = data;
                _customIcon = image;
                RefreshIcon();
                CloseIconEditor();
            }
        }
        catch (Exception)
        {
            if (!cancellation.IsCancellationRequested)
            {
                IconError.Text = GetLocalizedString(address is null ? StringNames.ModelSettingsIconFileError
                    : address == IconWebsite ? StringNames.ModelSettingsIconWebsiteError : StringNames.ModelSettingsIconUrlError);
                IconError.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _pending = null;
            SetBusy(false, icon: true);
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        _pending?.Cancel();
        KeyBox.Password = string.Empty;
    }

    private async void OnTestClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        => await SaveAsync(args, discover: true);

    private async void OnSaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        => await SaveAsync(args, discover: false);

    private async Task SaveAsync(ContentDialogButtonClickEventArgs args, bool discover)
    {
        args.Cancel = true;
        if (_pending is not null || FormatPicker.SelectedIndex < 0)
        {
            return;
        }

        if (IconPicker.IsChecked == true)
        {
            CloseIconEditor();
        }

        using var cancellation = new CancellationTokenSource();
        _pending = cancellation;
        SetBusy(true);
        Message.Text = GetLocalizedString(discover ? StringNames.ModelSettingsReading : StringNames.ModelSettingsLoading);
        Message.Visibility = Visibility.Visible;
        try
        {
            var state = await _workspace.SaveAsync(_connection?.Id, DisplayName.Text.Trim(), _selected,
                Endpoint.Text.Trim(), KeyBox.Password, discover, cancellation.Token, iconData: _iconData);
            if (!cancellation.IsCancellationRequested)
            {
                SavedState = state;
                Discovered = discover;
                Hide();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Message.Text = ex is InvalidOperationException ? ex.Message : GetLocalizedString(StringNames.ModelSettingsError);
        }
        finally
        {
            _pending = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, bool icon = false)
    {
        IsPrimaryButtonEnabled = IsSecondaryButtonEnabled = DisplayName.IsEnabled = KeyBox.IsEnabled = Endpoint.IsEnabled = !busy;
        FormatPicker.IsEnabled = Protocol.IsEnabled = !busy && _connection is null;
        IconPicker.IsEnabled = !busy || icon;
        if (icon)
        {
            ChooseIcon.IsEnabled = IconUrl.IsEnabled = IconWebsite.IsEnabled = UseImage.IsEnabled = FetchIcon.IsEnabled = !busy;
            ResetIcon.IsEnabled = !busy && !string.IsNullOrEmpty(_iconData ?? _connection?.IconData);
            IconProgress.IsActive = busy;
            return;
        }

        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
    }
}
