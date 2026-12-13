// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Globalization;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>服务列表和窄窗选择器共享一份已解码的本地图标。</summary>
public sealed class ProviderAppearance : ObservableObject
{
    private ImageSource? _icon;

    internal ProviderAppearance(ModelConnection connection)
    {
        Name = connection.Name;
        Initial = GetInitial(Name);
        _icon = GetBrand(connection.Endpoint);
        if (!string.IsNullOrEmpty(connection.IconData))
        {
            _ = LoadImageAsync(connection.IconData);
        }
    }

    public string Name { get; }

    public string Initial { get; }

    public ImageSource? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    public override string ToString() => Name;

    internal static string GetInitial(string name)
        => string.IsNullOrWhiteSpace(name) ? "?" : StringInfo.GetNextTextElement(name.TrimStart()).ToUpperInvariant();

    internal static ImageSource? GetBrand(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            return null;
        }

        var brand = uri.Host switch
        {
            "api.openai.com" => "openai",
            "api.anthropic.com" => "anthropic",
            "generativelanguage.googleapis.com" => "gemini",
            "openrouter.ai" => "openrouter",
            "ollama.com" => "ollama",
            var host when host.EndsWith(".openai.azure.com", StringComparison.OrdinalIgnoreCase) => "azure",
            _ when uri.IsLoopback && uri.Port == 3425 => "magpie",
            _ when uri.IsLoopback && uri.Port == 11434 => "ollama",
            _ => null,
        };

        return brand is null ? null : new BitmapImage
        {
            DecodePixelWidth = 64,
            UriSource = new Uri($"ms-appx:///Assets/AIProviders/{brand}.png"),
        };
    }

    private async Task LoadImageAsync(string data)
        => Icon = await ModelIconImage.DecodeAsync(data) ?? Icon;
}
