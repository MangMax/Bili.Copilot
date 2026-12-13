// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using static BiliCopilot.UI.Controls.Settings.ModelCatalogRow;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>逐项查看当前连接的能力依据，单独保存本地标注。</summary>
public sealed partial class ModelDetailsDialog : ContentDialog
{
    private readonly ModelConnection _connection;
    private readonly ModelDescriptor? _model;
    private readonly ModelDescriptor? _catalog;
    private readonly bool _annotated;
    private readonly ModelRole[] _roles;
    private readonly string[] _levels = [];
    private readonly Dictionary<ModelAbility, ComboBox> _edits = [];
    private readonly string[] _options =
    [
        GetLocalizedString(StringNames.ModelSettingsUnknown),
        GetLocalizedString(StringNames.ModelSettingsSupported),
        GetLocalizedString(StringNames.ModelSettingsUnsupported),
    ];

    internal ModelDetailsDialog(ModelConnection connection, ModelDescriptor? model, ModelRole role, ModelChoice? current)
    {
        _connection = connection;
        _model = model;
        _catalog = connection.Catalog.FirstOrDefault(m => m.Id == model?.Id);
        _annotated = connection.Overrides.Any(m => m.Id == model?.Id);
        _roles = Roles.Where(r => model is not null && ModelEndpoints.CanSetDefault(model, r)).ToArray();
        InitializeComponent();
        Source.Text = connection.Name;
        if (model is null)
        {
            Title = GetLocalizedString(StringNames.ModelSettingsManual);
            BeginEdit();
            return;
        }

        Identifier.Text = model.Id;
        Identifier.IsReadOnly = true;
        Source.Text += $" · {GetLocalizedString(StringNames.ModelSettingsContext)} {model.Context?.ToString("N0") ?? _options[0]}";
        if (_annotated)
        {
            CurrentLabel.Text = GetLocalizedString(StringNames.ModelSettingsSourceLocal);
            Restore.Visibility = Visibility.Visible;
            if (_catalog is null)
            {
                Restore.Content = GetLocalizedString(StringNames.ModelSettingsRemoveManual);
            }

            Restore.Click += (_, _) =>
            {
                RestoreRequested = true;
                Hide();
            };
        }

        if (_roles.Length > 0)
        {
            _levels = ReasoningOptions.For(connection, model);
            Effort.ItemsSource = _levels.Select(ModelEffortLabel.Name).Prepend(ModelEffortLabel.Name(null)).ToArray();
            Effort.SelectedIndex = current?.ConnectionId == connection.Id && current.ModelId == model.Id
                ? Array.IndexOf(_levels, current.Effort) + 1 : 0;
            Purpose.SelectionChanged += (_, _) => Effort.Visibility = Purpose.SelectedIndex >= 0
                && SelectedRole == ModelRole.Text && _levels.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Purpose.ItemsSource = _roles.Select(RoleName).ToArray();
            Purpose.SelectedIndex = Math.Max(0, Array.IndexOf(_roles, role));
        }
        else
        {
            IsPrimaryButtonEnabled = false;
            Purpose.Visibility = Visibility.Collapsed;
            NoRole.Visibility = Visibility.Visible;
        }

        Note.Text = GetLocalizedString(StringNames.ModelSettingsAbilityOrigin);
        ShowSupported(model);
    }

    internal bool RestoreRequested { get; private set; }

    internal ModelDescriptor? Annotation { get; private set; }

    internal string? SelectedEffort => SelectedRole == ModelRole.Text && Effort.SelectedIndex > 0 ? _levels[Effort.SelectedIndex - 1] : null;

    internal ModelRole SelectedRole => _roles[Purpose.SelectedIndex];

    private void OnEditClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        BeginEdit();
    }

    private void BeginEdit()
    {
        IsPrimaryButtonEnabled = true;
        PrimaryButtonText = GetLocalizedString(_model is null ? StringNames.Add : StringNames.ModelSettingsSaveAnnotation);
        SecondaryButtonText = string.Empty;
        Effort.Visibility = Purpose.Visibility = NoRole.Visibility = Restore.Visibility = Visibility.Collapsed;
        CurrentLabel.Text = GetLocalizedString(StringNames.ModelSettingsSourceLocal);
        Note.Text = GetLocalizedString(StringNames.ModelSettingsAnnotationHint);
        if (_catalog is { Conflicts: not ModelAbility.None })
        {
            EvidenceLabel.Text = GetLocalizedString(StringNames.ModelSettingsServiceAndModels);
        }

        Supported.Visibility = Visibility.Collapsed;
        AnnotationEditor.Visibility = Visibility.Visible;
        AddEditors(StringNames.Input, Inputs);
        AddEditors(StringNames.Output, Outputs);
        AddEditors(StringNames.ModelSettingsFunctions, Features);
    }

    private void ShowSupported(ModelDescriptor model)
    {
        Conflict.Visibility = _catalog is { Conflicts: not ModelAbility.None } ? Visibility.Visible : Visibility.Collapsed;
        var badges = ModelAbilityBadge.For(model);
        if (badges.Length == 0)
        {
            Supported.Children.Add(Label(GetLocalizedString(StringNames.ModelSettingsNoAbilities), 0));
            return;
        }

        AddIcons(StringNames.Input, Inputs);
        AddIcons(StringNames.Output, Outputs);
        AddIcons(StringNames.ModelSettingsFunctions, Features);

        void AddIcons(StringNames title, IReadOnlyList<ModelAbility> group)
        {
            var items = badges.Where(b => group.Contains(b.Ability)).ToArray();
            if (items.Length == 0)
            {
                return;
            }

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Label(GetLocalizedString(title), 0));
            var icons = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 38, ItemHeight = 36 };
            Grid.SetColumn(icons, 1);
            foreach (var item in items)
            {
                var tile = new Border
                {
                    Style = (Style)Resources["IconTile"],
                    Child = new FontIcon { Glyph = item.Glyph, FontSize = 16 },
                };
                var origin = _annotated ? GetLocalizedString(StringNames.ModelSettingsSourceLocal)
                    : (model.Supplemented & item.Ability) != 0 ? "Models.dev" : GetLocalizedString(StringNames.ModelSettingsSource);
                var tip = $"{item.Label} · {origin}";
                ToolTipService.SetToolTip(tile, tip);
                AutomationProperties.SetName(tile, tip);
                icons.Children.Add(tile);
            }

            row.Children.Add(icons);
            Supported.Children.Add(row);
        }
    }

    private void AddEditors(StringNames title, IReadOnlyList<ModelAbility> abilities)
    {
        var group = GetLocalizedString(title);
        Abilities.Children.Add(new TextBlock
        {
            Text = group,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 4),
        });

        foreach (var ability in abilities)
        {
            var grid = new Grid { ColumnSpacing = 8, MinHeight = 40 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(Label(AbilityName(ability), 0));
            grid.Children.Add(Label(Evidence(ability), 1, Value(_catalog, ability)));
            var index = Value(_model, ability);
            // 外部补充、互相矛盾或目录没有列出的能力，须由用户明确标注后才算本地确认。
            if (!_annotated && _catalog is not null
                && (index == 2 || ((_catalog.Conflicts | _catalog.Supplemented) & ability) != 0))
            {
                index = 0;
            }

            var selector = new ComboBox
            {
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = _options,
                SelectedIndex = index,
            };
            AutomationProperties.SetAutomationId(selector, $"ModelAbility{ability}");
            AutomationProperties.SetName(selector, $"{group} · {AbilityName(ability)}");
            Grid.SetColumn(selector, 2);
            grid.Children.Add(selector);
            _edits.Add(ability, selector);
            Abilities.Children.Add(grid);
        }
    }

    private TextBlock Label(string text, int column, int? state = null)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (state is not null)
        {
            label.Style = (Style)Resources[state == 1 ? "DeclaredAbility" : "InactiveAbility"];
        }

        Grid.SetColumn(label, column);
        return label;
    }

    private static int Value(ModelDescriptor? descriptor, ModelAbility ability)
        => descriptor is null || (descriptor.Known & ability) == 0 ? 0 : (descriptor.Supported & ability) != 0 ? 1 : 2;

    private string Evidence(ModelAbility ability)
    {
        var index = Value(_catalog, ability);
        if (_catalog is null || index == 0)
        {
            return _options[0];
        }

        if ((_catalog.Conflicts & ability) != 0)
        {
            return $"{ServiceValue(index)} / {_options[3 - index]}";
        }

        return (_catalog.Supplemented & ability) != 0 ? $"Models.dev · {_options[index]}" : ServiceValue(index);
    }

    private string ServiceValue(int index)
        => index == 2 ? GetLocalizedString(StringNames.ModelSettingsUnlisted) : _options[index];

    private void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_edits.Count == 0)
        {
            return;
        }

        var id = Identifier.Text.Trim();
        if (id.Length == 0 || (_model is null && _connection.Models.Any(m => m.Id == id)))
        {
            args.Cancel = true;
            ErrorMessage.Text = GetLocalizedString(id.Length == 0 ? StringNames.ModelSettingsEmptyId : StringNames.ModelAlreadyExist);
            ErrorMessage.Visibility = Visibility.Visible;
            return;
        }

        var known = ModelAbility.None;
        var supported = ModelAbility.None;
        foreach (var (ability, selector) in _edits)
        {
            if (selector.SelectedIndex > 0)
            {
                known |= ability;
                if (selector.SelectedIndex == 1)
                {
                    supported |= ability;
                }
            }
        }

        Annotation = new ModelDescriptor(id, supported, known, _model?.Context, _model?.Name);
    }
}
