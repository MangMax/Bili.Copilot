// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Controls.Primitives;
using static BiliCopilot.UI.Controls.Settings.ModelCatalogRow;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>按连接浏览模型目录并管理每种用途的默认模型。</summary>
public sealed partial class ModelServiceSettingControl : UserControl
{
    private ModelState _state = new([], []);
    private ModelConnection? _selected;
    private ModelCatalogRow[] _rows = [];
    private CancellationTokenSource? _operation;
    private ContentDialog? _dialog;
    private bool _updating;
    private int _session;

    public ModelServiceSettingControl()
    {
        InitializeComponent();
        InputFilter.ItemsSource = Inputs.Select(AbilityName).Prepend(GetLocalizedString(StringNames.ModelSettingsAllInputs)).ToArray();
        OutputFilter.ItemsSource = Outputs.Select(AbilityName).Prepend(GetLocalizedString(StringNames.ModelSettingsAllOutputs)).ToArray();
        InputFilter.SelectedIndex = OutputFilter.SelectedIndex = 0;
        Role.ItemsSource = Roles.Select(r => $"{GetLocalizedString(StringNames.Default)} · {RoleName(r)}").ToArray();
        Role.SelectedIndex = 0;
    }

    private ModelRole SelectedRole => Roles[Math.Max(0, Role.SelectedIndex)];

    internal Task ActivateAsync()
        => RunAsync((workspace, token) => workspace.LoadAsync(token), progress: StringNames.ModelSettingsLoading);

    internal void Deactivate()
    {
        _session++;
        _operation?.Cancel();
        _operation = null;
        _dialog?.Hide();
        _dialog = null;
        ClearNotice();
        Connected.Visibility = Empty.Visibility = Busy.Visibility = Visibility.Collapsed;
        Progress.IsActive = false;
        _selected = null;
        _state = new([], []);
        _rows = [];
        Results.ItemsSource = Connections.ItemsSource = CompactConnections.ItemsSource = null;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 832;
        Sidebar.Visibility = Show(wide);
        CompactConnections.Visibility = Show(!wide);
    }

    private void OnCatalogSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width == e.PreviousSize.Width)
        {
            return;
        }

        var inline = e.NewSize.Width >= 614;
        Grid.SetColumnSpan(SearchBox, inline ? 1 : 2);
        Grid.SetColumn(Filters, inline ? 1 : 0);
        Grid.SetColumnSpan(Filters, inline ? 1 : 2);
        Grid.SetRow(Filters, inline ? 0 : 1);
        Filters.Margin = new Thickness(0, inline ? 0 : 6, 0, 0);
        Filters.Width = inline ? 384 : double.NaN;
        var wide = e.NewSize.Width >= 700;
        Grid.SetColumn(DefaultLabel, inline ? 1 : 0);
        Grid.SetColumnSpan(DefaultLabel, inline ? 1 : 3);
        Grid.SetRow(DefaultLabel, inline ? 0 : 1);
        Results.ItemTemplate = (DataTemplate)Resources[wide ? "WideRow" : "CompactRow"];
    }

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void OnConnectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && sender is Selector { SelectedIndex: >= 0 } selector && selector.SelectedIndex < _state.Connections.Count)
        {
            ClearNotice();
            SelectConnection(_state.Connections[selector.SelectedIndex]);
        }
    }

    private void Apply(ModelState state)
    {
        var added = state.Connections.FirstOrDefault(c => !_state.Connections.Any(old => old.Id == c.Id));
        var current = state.Connections.FirstOrDefault(c => c.Id == _selected?.Id);
        _state = state;
        _updating = true;
        var providers = state.Connections.Select(c => new ProviderAppearance(c)).ToArray();
        Connections.ItemsSource = providers;
        CompactConnections.ItemsSource = providers;
        _updating = false;
        SelectConnection(added ?? current ?? state.Connections.FirstOrDefault());
    }

    private void SelectConnection(ModelConnection? connection)
    {
        var changed = connection?.Id != _selected?.Id;
        _selected = connection;
        var empty = connection is null;
        Empty.Visibility = Show(empty);
        Heading.Visibility = Show(!empty);
        Grid.SetColumn(AddService, empty ? 0 : 2);
        Grid.SetColumnSpan(AddService, empty ? 3 : 1);
        Grid.SetRow(AddService, empty ? 1 : 0);
        AddService.HorizontalAlignment = empty ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        AddService.Margin = empty ? new Thickness(0, 18, 0, 30) : new Thickness(0);
        Connected.Visibility = Show(connection is not null);
        if (connection is null)
        {
            _rows = [];
            Results.ItemsSource = null;
            return;
        }

        _updating = true;
        var index = _state.Connections.TakeWhile(c => c.Id != connection.Id).Count();
        Connections.SelectedIndex = CompactConnections.SelectedIndex = index;
        ConnectionName.Text = connection.Name;
        ToolTipService.SetToolTip(ConnectionName, connection.Name);
        var lastRead = connection.UpdatedAt is { } time
            ? string.Format(GetLocalizedString(StringNames.ModelSettingsUpdated), time.ToLocalTime())
            : GetLocalizedString(StringNames.ModelSettingsLocalOnly);
        ConnectionInfo.Text = $"{ModelConnectionDialog.ProtocolName(connection.Protocol)} · {lastRead} · {connection.Endpoint}";
        ToolTipService.SetToolTip(ConnectionInfo, ConnectionInfo.Text);
        Enrich.Visibility = Show(ModelEndpoints.CanEnrich(connection));
        Enrich.IsEnabled = connection.Catalog.Count > 0;
        var manual = connection.Overrides.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var defaults = _state.Defaults.Where(pair => pair.Value.ConnectionId == connection.Id)
            .ToLookup(pair => pair.Value.ModelId, pair => RoleName(pair.Key), StringComparer.Ordinal);
        _rows = connection.Models.Select(m => new ModelCatalogRow(
            m,
            defaults.Contains(m.Id) ? string.Format(GetLocalizedString(StringNames.ModelSettingsDefaultRoles), string.Join("、", defaults[m.Id])) : string.Empty,
            manual.Contains(m.Id))).ToArray();
        if (changed)
        {
            ResetFilters();
        }

        _updating = false;
        Filter();
        ShowDefault();
    }

    private void OnRoleChanged(object sender, SelectionChangedEventArgs e) => ShowDefault();

    private void ShowDefault()
    {
        if (_selected is null)
        {
            return;
        }

        if (!_state.Defaults.TryGetValue(SelectedRole, out var choice))
        {
            DefaultLabel.Text = GetLocalizedString(StringNames.ModelSettingsNotSet);
            ClearDefault.IsEnabled = false;
            return;
        }

        ClearDefault.IsEnabled = true;
        var connection = _state.Connections.FirstOrDefault(c => c.Id == choice.ConnectionId);
        var model = connection?.Models.FirstOrDefault(m => m.Id == choice.ModelId);
        var label = $"{connection?.Name} · {choice.ModelId}" + ModelEffortLabel.Suffix(choice.Effort);
        DefaultLabel.Text = model is not null && ModelEndpoints.CanSetDefault(model, SelectedRole)
            ? label
            : string.Format(GetLocalizedString(StringNames.ModelSettingsUnavailable), label);
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => Filter();

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => Filter();

    private void OnToolsToggled(object sender, RoutedEventArgs e) => Filter();

    private void OnClearFilters(object sender, RoutedEventArgs e) => ResetAndFilter();

    private void ResetAndFilter()
    {
        _updating = true;
        ResetFilters();
        _updating = false;
        Filter();
    }

    private void ResetFilters()
    {
        Query.Text = string.Empty;
        InputFilter.SelectedIndex = OutputFilter.SelectedIndex = 0;
        ToolFilter.IsChecked = false;
    }

    private void Filter()
    {
        if (_updating || _selected is null)
        {
            return;
        }

        var query = Query.Text.Trim();
        var required = ToolFilter.IsChecked == true ? ModelAbility.Tools : ModelAbility.None;
        if (InputFilter.SelectedIndex > 0)
        {
            required |= Inputs[InputFilter.SelectedIndex - 1];
        }

        if (OutputFilter.SelectedIndex > 0)
        {
            required |= Outputs[OutputFilter.SelectedIndex - 1];
        }

        var matches = _rows.Where(row => (row.Model.Supported & required) == required
            && (row.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Title.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        CountLabel.Text = string.Format(GetLocalizedString(StringNames.ModelSettingsCount), matches.Length);
        AbilityHint.Text = matches.Length == 0 ? string.Empty
            : GetLocalizedString(matches.Any(row => row.Badges.Count > 0) ? StringNames.ModelSettingsAbilityTip : StringNames.ModelSettingsNoAbilities);
        Results.ItemsSource = matches;
        NoResults.Visibility = Show(matches.Length == 0);
        NoResultsMessage.Text = GetLocalizedString(_rows.Length == 0 ? StringNames.ModelSettingsNoCatalog : StringNames.ModelSettingsNoMatches);
        ClearFilters.Visibility = Show(_rows.Length != 0);
    }

    private async void OnAdd(object sender, RoutedEventArgs e) => await EditConnectionAsync(null);

    private async void OnConfigure(object sender, RoutedEventArgs e) => await EditConnectionAsync(_selected);

    private async Task EditConnectionAsync(ModelConnection? connection)
    {
        var session = _session;
        var dialog = new ModelConnectionDialog(this.Get<ModelWorkspace>(), connection);
        await ShowDialogAsync(dialog);
        if (_session == session && dialog.SavedState is { } state)
        {
            Apply(state);
            Notify(dialog.Discovered ? CatalogCount() : GetLocalizedString(StringNames.ModelSettingsSaved));
        }
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (_selected is { } connection)
        {
            await RunAsync((workspace, token) => workspace.RefreshAsync(connection.Id, token),
                progress: StringNames.ModelSettingsReading, showCount: true);
        }
    }

    private async void OnEnrich(object sender, RoutedEventArgs e)
    {
        if (_selected is { } connection && await ConfirmAsync(StringNames.ModelSettingsEnrich,
            GetLocalizedString(StringNames.ModelSettingsEnrichHint), StringNames.Confirm))
        {
            await RunAsync((workspace, token) => workspace.EnrichAsync(connection.Id, token),
                progress: StringNames.ModelSettingsReading, message: GetLocalizedString(StringNames.ModelSettingsEnriched));
        }
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_selected is { } connection && await ConfirmAsync(StringNames.ModelSettingsRemove,
            string.Format(GetLocalizedString(StringNames.ModelSettingsRemoveHint), connection.Name), StringNames.Delete))
        {
            await RunAsync((workspace, _) => workspace.RemoveAsync(connection.Id));
        }
    }

    private async void OnClearDefault(object sender, RoutedEventArgs e)
    {
        var role = SelectedRole;
        if (await ConfirmAsync(StringNames.ModelSettingsClearDefault,
            string.Format(GetLocalizedString(StringNames.ModelSettingsClearHint), RoleName(role), DefaultLabel.Text), StringNames.Clear))
        {
            await RunAsync((workspace, _) => workspace.SetDefaultAsync(role, null, null));
        }
    }

    private async void OnManual(object sender, RoutedEventArgs e) => await ShowModelAsync(null);

    private async void OnModelClick(object sender, ItemClickEventArgs e)
        => await ShowModelAsync(((ModelCatalogRow)e.ClickedItem).Model);

    private async Task ShowModelAsync(ModelDescriptor? model)
    {
        if (_selected is not { } connection)
        {
            return;
        }

        var session = _session;
        var dialog = new ModelDetailsDialog(connection, model, SelectedRole, _state.Defaults.GetValueOrDefault(ModelRole.Text));
        var result = await ShowDialogAsync(dialog);
        if (session != _session)
        {
            return;
        }

        if (dialog.RestoreRequested && model is not null)
        {
            var fromCatalog = connection.Catalog.Any(m => m.Id == model.Id);
            var action = fromCatalog ? StringNames.ModelSettingsReset : StringNames.ModelSettingsRemoveManual;
            var hint = fromCatalog ? StringNames.ModelSettingsResetConfirm : StringNames.ModelSettingsRemoveManualConfirm;
            if (await ConfirmAsync(action, string.Format(GetLocalizedString(hint), model.Id), action))
            {
                await RunAsync((workspace, _) => workspace.ResetModelAsync(connection.Id, model.Id));
            }
        }
        else if (result == ContentDialogResult.Primary)
        {
            if (dialog.Annotation is { } annotation)
            {
                if (model is null)
                {
                    ResetAndFilter();
                }

                await RunAsync((workspace, _) => workspace.SetModelAsync(connection.Id, annotation));
            }
            else if (model is not null)
            {
                var role = dialog.SelectedRole;
                Role.SelectedIndex = Roles.TakeWhile(r => r != role).Count();
                await RunAsync((workspace, _) => workspace.SetDefaultAsync(role, connection.Id, model.Id, dialog.SelectedEffort),
                    message: string.Format(GetLocalizedString(StringNames.ModelSettingsDefaulted), model.Id, RoleName(role)));
            }
        }
    }

    private async Task<bool> ConfirmAsync(StringNames title, string content, StringNames accept)
        => await ShowDialogAsync(new ContentDialog
        {
            Title = GetLocalizedString(title),
            Content = content,
            PrimaryButtonText = GetLocalizedString(accept),
            CloseButtonText = GetLocalizedString(StringNames.Cancel),
            DefaultButton = ContentDialogButton.Close,
        }) == ContentDialogResult.Primary;

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialog is not null || XamlRoot is null)
        {
            return ContentDialogResult.None;
        }

        _dialog = dialog;
        try
        {
            dialog.XamlRoot = XamlRoot;
            dialog.RequestedTheme = ActualTheme;
            var result = await dialog.ShowAsync();
            return _dialog == dialog ? result : ContentDialogResult.None;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Notify(GetLocalizedString(StringNames.ModelSettingsError), InfoBarSeverity.Error);
            return ContentDialogResult.None;
        }
        finally
        {
            if (_dialog == dialog)
            {
                _dialog = null;
            }
        }
    }

    private async void OnRetry(object sender, RoutedEventArgs e) => await ActivateAsync();

    private void OnCancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private async Task RunAsync(Func<ModelWorkspace, CancellationToken, Task<ModelState>> action,
        StringNames? progress = null, string? message = null, bool showCount = false)
    {
        if (_operation is not null)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        Main.IsEnabled = false;
        ClearNotice();
        if (progress is { } label)
        {
            Busy.Visibility = Visibility.Visible;
            ProgressText.Text = GetLocalizedString(label);
            Progress.IsActive = true;
            CancelOperation.Visibility = Show(label == StringNames.ModelSettingsReading);
        }

        try
        {
            var state = await action(this.Get<ModelWorkspace>(), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Apply(state);

            if (showCount || message is not null)
            {
                Notify(message ?? CatalogCount());
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                Report(ex, progress == StringNames.ModelSettingsLoading, showCount);
            }
        }
        finally
        {
            if (_operation == cancellation)
            {
                _operation = null;
                Busy.Visibility = Visibility.Collapsed;
                Progress.IsActive = false;
                Main.IsEnabled = true;
            }
        }
    }

    private string CatalogCount()
        => string.Format(GetLocalizedString(StringNames.ModelSettingsReady), _selected?.Catalog.Count ?? 0);

    private void Report(Exception exception, bool retry = false, bool stale = false)
    {
        var reason = exception is InvalidOperationException ? exception.Message : GetLocalizedString(StringNames.ModelSettingsError);
        if (stale && _selected?.UpdatedAt is not null)
        {
            reason += " " + GetLocalizedString(StringNames.ModelSettingsUnavailableService);
        }

        Notify(reason, InfoBarSeverity.Error);
        RetryButton.Visibility = Show(retry);
    }

    private void ClearNotice()
    {
        Notice.IsOpen = false;
        Success.Visibility = Visibility.Collapsed;
    }

    private void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        ClearNotice();
        if (severity == InfoBarSeverity.Success)
        {
            SuccessText.Text = message;
            ToolTipService.SetToolTip(SuccessText, message);
            Success.Visibility = Visibility.Visible;
            return;
        }

        Notice.Severity = severity;
        Notice.Message = message;
        RetryButton.Visibility = Visibility.Collapsed;
        Notice.IsOpen = true;
    }
}
