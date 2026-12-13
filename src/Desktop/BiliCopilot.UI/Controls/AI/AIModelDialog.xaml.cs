// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.AI;

public sealed record ModelPickerRow(ModelConnection Connection, ModelDescriptor Model, bool IsDefault)
{
    public string Title => Model.Name ?? Model.Id;

    public string Detail => $"{Connection.Name} · {Model.Id}" + (IsDefault ? $" · {GetLocalizedString(StringNames.Default)}" : string.Empty);

    internal bool Matches(ModelChoice? choice) => Connection.Id == choice?.ConnectionId && Model.Id == choice.ModelId;
}

public sealed partial class AIModelDialog : ContentDialog
{
    private readonly ModelPickerRow[] _rows;
    private readonly ModelChoice? _default;
    private ModelChoice? _selected;
    private string[] _levels = [];

    internal AIModelDialog(ModelState state, ModelChoice? local)
    {
        _default = state.Defaults.GetValueOrDefault(ModelRole.Text);
        _selected = local ?? _default;
        _rows = state.Connections.Where(c => c.HasKey || !ModelEndpoints.NeedsInferenceKey(c))
            .SelectMany(c => c.Models.Where(m => ModelEndpoints.CanSetDefault(m, ModelRole.Text))
                .Select(m => new ModelPickerRow(c, m, c.Id == _default?.ConnectionId && m.Id == _default.ModelId)))
            .OrderByDescending(r => r.Matches(_selected)).ThenByDescending(r => r.IsDefault).ToArray();
        InitializeComponent();
        if (local is not null)
        {
            SecondaryButtonText = GetLocalizedString(StringNames.ModelFollowDefault);
        }

        Filter();
    }

    internal ModelChoice? Choice => Models.SelectedItem is ModelPickerRow row
        ? new(row.Connection.Id, row.Model.Id) { Effort = Effort.SelectedIndex > 0 ? _levels[Effort.SelectedIndex - 1] : null }
        : null;

    private void OnSearch(object sender, TextChangedEventArgs args) => Filter();

    private void Filter()
    {
        _selected = Choice ?? _selected;
        var query = Query.Text.Trim();
        var rows = _rows.Where(r => r.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || r.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Models.ItemsSource = rows;
        Models.SelectedItem = rows.FirstOrDefault(r => r.Matches(_selected));
        IsPrimaryButtonEnabled = Models.SelectedItem is not null;
        Empty.Visibility = rows.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = GetLocalizedString(_rows.Length == 0 ? StringNames.ModelPickerEmpty : StringNames.ModelSearchEmpty);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs args)
    {
        IsPrimaryButtonEnabled = Models.SelectedItem is not null;
        EffortRow.Visibility = Visibility.Collapsed;
        if (Models.SelectedItem is ModelPickerRow row)
        {
            _levels = ReasoningOptions.For(row.Connection, row.Model);
            var current = row.Matches(_selected) ? _selected : row.IsDefault ? _default : null;
            Effort.ItemsSource = _levels.Select(ModelEffortLabel.Name).Prepend(ModelEffortLabel.Name(null)).ToArray();
            Effort.SelectedIndex = Array.IndexOf(_levels, current?.Effort) + 1;
            EffortRow.Visibility = _levels.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
