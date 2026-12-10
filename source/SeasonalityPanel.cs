using System;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KeyCollector.Project;
using KeyCollector.Providers.Models;
using KeyCollector.Services;

internal sealed class SeasonalityPanel : UserControl
{
    internal const string PaneName = "XmlRiverSeasonality";
    internal const string Caption = "Сезонность XMLRiver";

    private readonly IDataGridManager grid;
    private readonly Func<IProjectManager> currentProject;
    private readonly TextBlock status = new TextBlock { Margin = new Thickness(0, 0, 0, 5), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid results = SeasonalityWindow.CreateGrid();
    private readonly SeasonalityDetails details = new SeasonalityDetails();
    private int revision;

    internal SeasonalityPanel(IDataGridManager grid, Func<IProjectManager> currentProject)
    {
        this.grid = grid;
        this.currentProject = currentProject;

        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(status);
        root.Children.Add(details.WithResults(results));
        Content = root;

        SeasonalityWindow.Column(results, "Запуск", "CollectedAt");
        SeasonalityWindow.Column(results, "Маска", "MaskDisplay");
        SeasonalityWindow.Column(results, "С", "Start");
        SeasonalityWindow.Column(results, "По", "End");
        SeasonalityWindow.Column(results, "Регионы", "RegionNames");
        SeasonalityWindow.Column(results, "Устройства", "Devices");
        SeasonalityWindow.Column(results, "Итого", "Total");
        SeasonalityWindow.Column(results, "Покрытие", "Coverage");
        results.SelectionChanged += (sender, args) =>
        {
            var selected = results.SelectedItem as SavedSeasonality;
            details.ShowSeries(selected);
        };
        Loaded += (sender, args) =>
        {
            grid.SelectedDataItems.CollectionChanged += SelectionChanged;
            Refresh();
        };
        Unloaded += (sender, args) =>
        {
            grid.SelectedDataItems.CollectionChanged -= SelectionChanged;
            revision++;
        };
    }

    private void SelectionChanged(object sender, NotifyCollectionChangedEventArgs args)
    {
        Refresh();
    }

    internal async void Refresh()
    {
        if (!IsLoaded)
            return;
        int current = ++revision;
        try
        {
            // A grid selection can emit several successive collection changes.
            await Task.Delay(120);
            if (current != revision)
                return;
            var project = currentProject();
            results.ItemsSource = null;
            var selected = grid.SelectedDataItems.OfType<IKeywordItem>()
                .Where(keyword => project != null && ReferenceEquals(keyword.KeywordsManager.ProjectManager, project))
                .GroupBy(keyword => keyword.Id).Select(rows => rows.First()).ToArray();
            if (selected.Length == 0)
            {
                status.Text = "Выдели одну или несколько фраз в основной таблице.";
                return;
            }

            status.Text = selected.Length == 1 ? selected[0].KeyText : "Выделено фраз: " + selected.Length;
            var keywordIds = selected.Select(keyword => keyword.Id).ToArray();
            var history = await Task.Run(() =>
            {
                var saved = new SeasonalityStore(project).Read(keywordIds);
                return keywordIds.Length == 1 ? saved.ToArray() : SavedSeasonality.CombinedLatest(saved, keywordIds.Length).ToArray();
            });
            if (current != revision || !ReferenceEquals(project, currentProject()))
                return;
            results.ItemsSource = history;
            if (history.Length > 0)
                results.SelectedIndex = 0;
            else
                status.Text += selected.Length == 1 ? " — сезонность ещё не собрана." :
                    " — нет общего периода с одинаковыми параметрами сбора.";
        }
        catch (Exception error)
        {
            Program.Log("seasonality panel refresh failed type=" + error.GetType().Name);
            if (current == revision)
                status.Text = "Не удалось прочитать историю сезонности.";
        }
    }
}
