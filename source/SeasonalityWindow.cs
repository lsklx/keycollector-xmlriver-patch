using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using KeyCollector.Project;
using KeyCollector.Project.Models;

internal sealed class SeasonalityWindow : Window
{
    private const int DwmWindowCornerPreference = 33;
    private const uint DwmDoNotRound = 1;
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint color, int size);

    private sealed class GroupChoice
    {
        internal readonly string Name;
        internal readonly long[] Ids;

        internal GroupChoice(string name, long[] ids)
        {
            Name = name;
            Ids = ids;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    private readonly SimpleClientProvider provider;
    private readonly SeasonalityStore store;
    private readonly bool previousMonth;
    private readonly Func<Task> refreshFrequencies;
    private readonly ComboBox groups = new ComboBox { MinWidth = 220 };
    private readonly ComboBox rowsMode = new ComboBox
    {
        ItemsSource = new[] { "Отмеченные строки", "Строки с неполученными данными" }, SelectedIndex = 0
    };
    private readonly ComboBox grouping = new ComboBox { ItemsSource = new[] { "Месяцы", "Недели", "Дни" }, SelectedIndex = 0 };
    private readonly ComboBox periodPreset = new ComboBox
    {
        ItemsSource = new[] { "Предыдущий месяц", "Выбранный месяц", "Год (12 полных месяцев)", "Свой период" },
        SelectedIndex = 2
    };
    private readonly DatePicker start = new DatePicker { MinWidth = 120 };
    private readonly DatePicker end = new DatePicker { MinWidth = 120 };
    private readonly RegionPicker regions = new RegionPicker();
    private readonly CheckBox[] devices = {
        new CheckBox { Content = "Компьютеры", IsChecked = true, Tag = "desktop" },
        new CheckBox { Content = "Телефоны", IsChecked = true, Tag = "phone" },
        new CheckBox { Content = "Планшеты", IsChecked = true, Tag = "tablet" }
    };
    private readonly CheckBox[] masks = SeasonalityMasks.Defaults.Select(mask => new CheckBox { Content = mask, IsChecked = true }).ToArray();
    private readonly TextBox customMask = new TextBox { Text = SeasonalityMasks.Defaults[3], MinWidth = 124 };
    private readonly Button run = new Button { Content = "Собрать", MinWidth = 100 };
    private readonly Button cancel = new Button { Content = "Остановить", MinWidth = 100, IsEnabled = false };
    private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
    private readonly DataGrid results = CreateGrid();
    private readonly DataGrid detail = CreateGrid();
    private readonly StackPanel options = new StackPanel();
    private CancellationTokenSource activeRun;
    private bool updatingPeriod;
    private SeasonalityKeyword[] keywords;
    private readonly GroupChoice activeGroup;

    internal SeasonalityWindow(IProjectManager project, SimpleClientProvider provider, bool previousMonth = false,
        Func<Task> refreshFrequencies = null, int[] activeGroupIds = null, string activeGroupName = null, string regionPreferences = null)
    {
        this.provider = provider;
        this.previousMonth = previousMonth;
        this.refreshFrequencies = refreshFrequencies;
        if (regionPreferences != null)
            regions.Remember(this, regionPreferences);
        store = new SeasonalityStore(project);
        var activeIds = (activeGroupIds ?? new int[0]).Distinct().Select(id => (long)id).ToArray();
        if (activeIds.Length == 0)
            activeGroup = new GroupChoice("Выбери группу", activeIds);
        else if (activeIds.Length > 1)
            activeGroup = new GroupChoice("Активная мультигруппа (" + activeIds.Length + " групп)", activeIds);
        else
            activeGroup = new GroupChoice(string.IsNullOrWhiteSpace(activeGroupName) ? "Активная группа" :
                "Активная: " + activeGroupName, activeIds);
        Title = (previousMonth ? "Частоты имеющихся фраз через XMLRiver" : "Сезонность Wordstat через XMLRiver")
            .ToUpperInvariant();
        Width = previousMonth ? 840 : 1080;
        Height = previousMonth ? 320 : 670;
        MinWidth = 720;
        MinHeight = previousMonth ? 280 : 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (!SystemParameters.HighContrast)
        {
            var surface = new SolidColorBrush(Color.FromRgb(245, 246, 248));
            surface.Freeze();
            Background = surface;
            foreach (Type fieldType in new[] { typeof(ComboBox), typeof(TextBox), typeof(DatePicker), typeof(DatePickerTextBox) })
            {
                var style = new Style(fieldType, TryFindResource(fieldType) as Style);
                style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
                Resources[fieldType] = style;
            }
        }
        var root = new DockPanel { Margin = new Thickness(14) };
        var controls = new StackPanel();
        DockPanel.SetDock(controls, Dock.Top);
        root.Children.Add(controls);
        controls.Children.Add(options);
        if (previousMonth)
            options.Children.Add(Row("Строки", rowsMode, "Группа", groups));
        else
        {
            options.Children.Add(Row("Группа", groups, "Период", periodPreset));
            options.Children.Add(Row("Группировка", grouping, "С", start, "По", end));
        }
        options.Children.Add(Row("Регион", regions, "Устройства", devices[0], devices[1], devices[2]));
        masks[3].Content = "Своя маска";
        options.Children.Add(Row("Маски", masks[0], masks[1], masks[2], masks[3], customMask));
        controls.Children.Add(Row(run, cancel));
        controls.Children.Add(status);

        var tables = new Grid();
        tables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        tables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        tables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(detail, 2);
        tables.Children.Add(results);
        tables.Children.Add(detail);
        if (!previousMonth)
            root.Children.Add(tables);
        var frame = new DockPanel();
        var title = new WordstatTitleBar(this);
        DockPanel.SetDock(title, Dock.Top);
        frame.Children.Add(title);
        frame.Children.Add(root);
        Content = frame;

        Column(results, "Фраза", "Phrase");
        Column(results, "Группа", "Group");
        Column(results, "Маска", "Mask");
        Column(results, "С", "Start");
        Column(results, "По", "End");
        Column(results, "Регионы", "Regions");
        Column(results, "Устройства", "Devices");
        Column(results, "Итого", "Total");
        Column(results, "Покрытие", "Coverage");
        Column(detail, "Начало периода", "Date");
        Column(detail, "Запросов", "Count");

        ApplyPeriodPreset();
        periodPreset.SelectionChanged += (sender, args) => ApplyPeriodPreset(true);
        start.SelectedDateChanged += (sender, args) =>
        {
            if (periodPreset.SelectedIndex == 1)
                ApplyPeriodPreset();
        };
        LoadRows();
        if (!previousMonth)
            results.ItemsSource = store.Read();
        UpdateEstimate();

        results.SelectionChanged += (sender, args) => ShowDetails();
        groups.SelectionChanged += (sender, args) => UpdateEstimate();
        rowsMode.SelectionChanged += (sender, args) =>
        {
            try
            {
                LoadRows();
                UpdateEstimate();
            }
            catch (Exception error)
            {
                keywords = new SeasonalityKeyword[0];
                run.IsEnabled = false;
                status.Text = "Не удалось прочитать фразы: " + error.GetType().Name + ".";
            }
        };
        foreach (var mask in masks)
        {
            mask.Checked += (sender, args) => UpdateEstimate();
            mask.Unchecked += (sender, args) => UpdateEstimate();
        }
        customMask.TextChanged += (sender, args) => UpdateEstimate();
        run.Click += RunClicked;
        cancel.Click += (sender, args) => activeRun.Cancel();
        Closing += OnClosing;
    }

    private void ApplyPeriodPreset(bool chooseDefaultMonth = false)
    {
        if (previousMonth || updatingPeriod)
            return;
        updatingPeriod = true;
        try
        {
            int preset = periodPreset.SelectedIndex;
            bool custom = preset == 3;
            grouping.IsEnabled = custom;
            start.IsEnabled = custom || preset == 1;
            end.IsEnabled = custom;
            var now = DateTime.UtcNow.AddHours(3).Date;
            var currentMonth = new DateTime(now.Year, now.Month, 1);
            start.DisplayDateEnd = null;
            start.ToolTip = preset == 1 ? "Выбери любой день нужного завершённого месяца." : null;
            if (custom)
                return;

            grouping.SelectedIndex = 0;
            var first = currentMonth.AddMonths(preset == 2 ? -12 : -1);
            if (preset == 1 && !chooseDefaultMonth && start.SelectedDate.HasValue)
            {
                var chosen = start.SelectedDate.Value;
                first = new DateTime(chosen.Year, chosen.Month, 1);
            }
            start.SelectedDate = first;
            if (preset == 1)
                start.DisplayDateEnd = currentMonth.AddDays(-1);
            end.SelectedDate = preset == 2 ? currentMonth.AddDays(-1) : first.AddMonths(1).AddDays(-1);
        }
        finally
        {
            updatingPeriod = false;
        }
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        uint corners = DwmDoNotRound;
        DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref corners, sizeof(uint));
    }

    private bool MissingOnly
    {
        get { return previousMonth && rowsMode.SelectedIndex == 1; }
    }

    private void LoadRows()
    {
        var selectedGroup = groups.SelectedItem as GroupChoice;
        keywords = (MissingOnly ? store.WithMissingFrequencies() : store.Marked()).ToArray();
        var markedGroups = keywords.GroupBy(kw => kw.GroupId).Select(group => group.First()).ToArray();
        var choices = new[]
        {
            activeGroup,
            new GroupChoice(MissingOnly ? "Все группы с пустыми частотами" : "Все группы с отмеченными строками", null)
        }.Concat(markedGroups
            .Where(group => activeGroup.Ids.Length != 1 || activeGroup.Ids[0] != group.GroupId)
            .Select(group => new GroupChoice(group.Group + " (" + group.GroupId + ")", new[] { group.GroupId }))).ToArray();
        groups.ItemsSource = choices;
        groups.SelectedItem = selectedGroup == null ? activeGroup : choices.FirstOrDefault(choice =>
            selectedGroup.Ids == null ? choice.Ids == null :
            choice.Ids != null && choice.Ids.SequenceEqual(selectedGroup.Ids)) ?? activeGroup;
    }

    private SeasonalityKeyword[] SelectedKeywords()
    {
        var selected = groups.SelectedItem as GroupChoice;
        if (selected == null)
            return new SeasonalityKeyword[0];
        if (selected.Ids == null)
            return keywords;
        var ids = new HashSet<long>(selected.Ids);
        return keywords.Where(keyword => ids.Contains(keyword.GroupId)).ToArray();
    }

    private KeyValuePair<int, string>[] SelectedMasks()
    {
        return Enumerable.Range(0, masks.Length).Where(i => masks[i].IsChecked == true)
            .Select(i => new KeyValuePair<int, string>(i, i == 3 ? customMask.Text.Trim() : SeasonalityMasks.Defaults[i])).ToArray();
    }

    private void UpdateEstimate()
    {
        var rows = SelectedKeywords();
        var selectedMasks = SelectedMasks();
        int selectedFields = selectedMasks.Aggregate(0, (bits, mask) => bits | (1 << mask.Key));
        bool missing = MissingOnly;
        int eligibleRows = missing ? rows.Count(row => (row.MissingFrequencyFields & selectedFields) != 0) : rows.Length;
        long count = missing
            ? rows.Sum(row => (long)selectedMasks.Count(mask => (row.MissingFrequencyFields & (1 << mask.Key)) != 0))
            : (long)rows.Length * selectedMasks.Select(mask => mask.Value).Distinct(StringComparer.Ordinal).Count();
        run.IsEnabled = eligibleRows > 0 && selectedMasks.Length > 0;
        decimal estimatedCost = count * 25m / 1000m;
        status.Text = (previousMonth ? "Период: предыдущий полный месяц. " : "") +
            "Фраз к обработке: " + eligibleRows + ". Масок: " + selectedMasks.Length +
            ". Запросов к XMLRiver: до " + count +
            ". Стоимость: до " + estimatedCost.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) +
            " ₽ по ставке 25 ₽ за 1000 запросов, без учёта повторов при ошибках.";
    }

    private async void RunClicked(object sender, RoutedEventArgs args)
    {
        SeasonalityPeriod period = null;
        string regionList;
        string deviceList;
        var selectedMasks = SelectedMasks();
        bool missing = MissingOnly;
        SeasonalityKeyword[] rows = SelectedKeywords();
        try
        {
            if (!previousMonth)
            {
                if (!start.SelectedDate.HasValue || !end.SelectedDate.HasValue)
                    throw new ArgumentException("Укажи обе даты.");
                period = new SeasonalityPeriod(new[] { "month", "week", "day" }[grouping.SelectedIndex], start.SelectedDate.Value, end.SelectedDate.Value);
            }
            regionList = regions.GetRegionList();
            var selectedDevices = devices.Where(device => device.IsChecked == true).Select(device => (string)device.Tag).ToArray();
            if (selectedDevices.Length == 0)
                throw new ArgumentException("Выбери хотя бы одно устройство.");
            deviceList = selectedDevices.Length == devices.Length ? "" : string.Join(",", selectedDevices);
            foreach (var mask in selectedMasks)
                SeasonalityMasks.Build("проверочный запрос", mask.Value);
        }
        catch (ArgumentException error)
        {
            status.Text = error.Message;
            return;
        }

        activeRun = new CancellationTokenSource();
        options.IsEnabled = false;
        run.IsEnabled = false;
        cancel.IsEnabled = true;
        status.Text = previousMonth ? "Запрашиваю частоты Wordstat…" : "Запрашиваю историю Wordstat…";
        var progress = new Progress<string>(message => { if (activeRun != null) status.Text = message; });
        string outcome;
        try
        {
            outcome = await Task.Run(() => previousMonth
                ? CollectFrequencies(rows, selectedMasks, missing, regionList, deviceList, progress, activeRun.Token)
                : Collect(rows, selectedMasks.Select(mask => mask.Value).Distinct(StringComparer.Ordinal).ToArray(),
                    period, regionList, deviceList, progress, activeRun.Token));
        }
        catch (OperationCanceledException)
        {
            outcome = "Сбор остановлен. Уже записанные значения сохранены.";
        }
        catch (ProviderException error)
        {
            outcome = "XMLRiver остановил сбор. Код ошибки: " + error.Code + ". Уже записанные ряды сохранены.";
        }
        catch (Exception error)
        {
            outcome = "Сбор остановлен: " + error.GetType().Name + ".";
            Program.Log("seasonality batch failed type=" + error.GetType().Name);
        }
        cancel.IsEnabled = false;
        try
        {
            if (previousMonth)
            {
                if (refreshFrequencies != null)
                    await refreshFrequencies();
                LoadRows();
            }
            else
                results.ItemsSource = store.Read();
        }
        catch (Exception error)
        {
            outcome += " Чтение результатов: " + error.GetType().Name + ".";
        }
        finally
        {
            activeRun.Dispose();
            activeRun = null;
            options.IsEnabled = true;
        }
        UpdateEstimate();
        status.Text = outcome + " " + status.Text;
    }

    private string CollectFrequencies(SeasonalityKeyword[] rows, KeyValuePair<int, string>[] masks, bool missing,
        string regionList, string deviceList, IProgress<string> progress, CancellationToken token)
    {
        int saved = 0, failed = 0;
        var client = provider.Client;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var needed = missing ? masks.Where(mask => (row.MissingFrequencyFields & (1 << mask.Key)) != 0).ToArray() : masks;
            if (needed.Length == 0)
                continue;
            try
            {
                var fields = new IExternalFieldData[needed.Length];
                for (int i = 0; i < needed.Length; i++)
                {
                    var mask = needed[i];
                    string query = SeasonalityMasks.Build(row.Phrase, mask.Value);
                    int count = client.FetchFrequency(query, regionList, deviceList, token).Value;
                    fields[i] = new ExternalFieldData("Module_YandexWordstat", ExistingKeywordRowCollector.Fields[mask.Key]) { Value = count };
                }
                token.ThrowIfCancellationRequested();
                store.WriteFrequencies(row, fields);
                saved++;
            }
            catch (ProviderException error)
            {
                if (IsGlobalProviderFailure(error.Code))
                    throw;
                failed++;
                Program.Log("frequency request failed keywordId=" + row.Id + " providerCode=" + error.Code);
            }
            catch (System.IO.InvalidDataException)
            {
                failed++;
                Program.Log("frequency response or phrase invalid keywordId=" + row.Id);
            }
            if ((saved + failed) % 12 == 0)
                progress.Report("Обновлено строк: " + saved + ". Ошибок: " + failed + ".");
        }
        return "Обновлено строк: " + saved + ". Ошибок: " + failed + ".";
    }

    private string Collect(SeasonalityKeyword[] rows, string[] selectedMasks, SeasonalityPeriod period,
        string regionList, string deviceList, IProgress<string> progress, CancellationToken token)
    {
        int saved = 0, failed = 0, incomplete = 0;
        int expectedPeriods = period.Dates().Count();
        var client = provider.Client;
        foreach (var row in rows)
        {
            foreach (string mask in selectedMasks)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string query = SeasonalityMasks.Build(row.Phrase, mask);
                    var series = client.FetchSeasonality(query, regionList, deviceList, period, token);
                    token.ThrowIfCancellationRequested();
                    if (store.Save(row, mask, query, period, regionList, deviceList, series))
                    {
                        saved++;
                        if (series.Values.Count != expectedPeriods)
                            incomplete++;
                    }
                    else
                        failed++;
                }
                catch (ProviderException error)
                {
                    if (IsGlobalProviderFailure(error.Code))
                        throw;
                    failed++;
                    Program.Log("seasonality request failed keywordId=" + row.Id + " providerCode=" + error.Code);
                }
                catch (System.IO.InvalidDataException)
                {
                    failed++;
                    Program.Log("seasonality response or phrase invalid keywordId=" + row.Id);
                }
                if ((saved + failed) % 12 == 0)
                    progress.Report("Сохранено рядов: " + saved + ". Ошибок: " + failed + ".");
            }
        }
        return "Сохранено рядов: " + saved + ". С пропусками: " + incomplete + ". Ошибок: " + failed + ".";
    }

    private static bool IsGlobalProviderFailure(int code)
    {
        return code == 31 || code == 42 || code == 45 || code == 101 || code == 115 || code == 200 || code == 901;
    }

    private void ShowDetails()
    {
        var selected = results.SelectedItem as SavedSeasonality;
        detail.ItemsSource = null;
        if (selected == null)
            return;
        var period = new SeasonalityPeriod(selected.Grouping,
            DateTime.ParseExact(selected.Start, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime.ParseExact(selected.End, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        detail.ItemsSource = period.Dates().Select(date =>
        {
            string key = SeasonalitySeries.DateKey(date);
            long value;
            return new { Date = key, Count = selected.Values.TryGetValue(key, out value) ? (long?)value : null };
        }).ToArray();
    }

    private void OnClosing(object sender, CancelEventArgs args)
    {
        if (activeRun == null)
            return;
        args.Cancel = true;
        activeRun.Cancel();
    }

    private static WrapPanel Row(params object[] entries)
    {
        var panel = new WrapPanel();
        foreach (object entry in entries)
        {
            var item = entry as FrameworkElement ?? new TextBlock { Text = (string)entry };
            item.Margin = new Thickness(0, 4, 8, 4);
            item.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(item);
        }
        return panel;
    }

    private static DataGrid CreateGrid()
    {
        return new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
            EnableRowVirtualization = true, SelectionMode = DataGridSelectionMode.Single };
    }

    private static void Column(DataGrid grid, string header, string binding)
    {
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(binding) });
    }
}
