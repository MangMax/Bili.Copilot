// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Converters;
using BiliCopilot.UI.Icons;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.ViewModels.Items;
using Microsoft.UI.Xaml.Automation;
using System.Windows.Input;

namespace BiliCopilot.UI.Controls.Pgc;

/// <summary>
/// 动漫与影院的分区选择栏。
/// </summary>
public sealed partial class PgcSideHeader : UserControl
{
    public PgcSideHeader() => InitializeComponent();

    public ICommand? SelectSectionCommand { get; set; }

    public IEnumerable<IPgcSectionDetailViewModel>? Sections
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field = value;
            SectionSelector.Items.Clear();
            foreach (var section in value ?? [])
            {
                var title = PgcSectionTextConverter.GetText(section.SectionType);
                var item = new SelectorBarItem
                {
                    Tag = section,
                    Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, FontSize = 16, Glyph = GetGlyph(section.SectionType) },
                };
                ToolTipService.SetToolTip(item, title);
                AutomationProperties.SetName(item, title);
                SectionSelector.Items.Add(item);
            }

            SyncSelection();
        }
    }

    public IPgcSectionDetailViewModel? SelectedSection
    {
        get;
        set
        {
            field = value;
            SectionTitle.Text = value is null ? string.Empty : PgcSectionTextConverter.GetText(value.SectionType);
            SyncSelection();
        }
    }

    private static string GetGlyph(PgcSectionType sectionType)
        => sectionType switch
        {
            PgcSectionType.Timeline => IconGlyph.Timeline,
            PgcSectionType.Anime => IconGlyph.Dust,
            PgcSectionType.Movie => IconGlyph.MoviesAndTv,
            PgcSectionType.TV => IconGlyph.Tv,
            PgcSectionType.Documentary => IconGlyph.EarthLeaf,
            _ => throw new ArgumentOutOfRangeException(nameof(sectionType), sectionType, null)
        };

    private void SyncSelection()
        => SectionSelector.SelectedItem = SectionSelector.Items.FirstOrDefault(item => item.Tag == SelectedSection);

    private void OnSectionSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is IPgcSectionDetailViewModel section && section != SelectedSection)
        {
            SelectSectionCommand?.Execute(section);
        }
    }
}
