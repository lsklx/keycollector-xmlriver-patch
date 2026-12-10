using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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
using System.Windows.Threading;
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
    private readonly XmlRiverFrequencyStore frequencyStore;
    private readonly Func<Task> refreshFrequencies;
    private readonly Action refreshSeasonality;
    private readonly ComboBox groups = new ComboBox { MinWidth = 220 };
    private readonly ComboBox rowsMode = new ComboBox
    {
        ItemsSource = new[] { "Только отмеченные фразы", "Все фразы", "Фразы с пустыми частотами" }, SelectedIndex = 0
    };
    private readonly ComboBox grouping = new ComboBox { ItemsSource = new[] { "Месяцы", "Недели", "Дни" }, SelectedIndex = 0 };
    private readonly ComboBox periodPreset = new ComboBox
    {
        ItemsSource = new[] { "Предыдущий месяц", "Выбранный месяц", "Год (12 полных месяцев)", "Свой период", "Последние 60 дней" },
        SelectedIndex = 4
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
    private readonly bool?[] hiddenMaskChoices = new bool?[SeasonalityMasks.Defaults.Length];
    private readonly TextBox customMask = new TextBox { Text = SeasonalityMasks.Defaults[3], MinWidth = 124 };
    private readonly CheckBox updateFrequencyColumns = new CheckBox
    {
        Content = "Обновлять частоты в таблице фраз",
        ToolTip = "Обновить колонки XMLRiver за последний календарный месяц и за 12 полных месяцев."
    };
    private readonly Button run = new Button { Content = "Собрать", MinWidth = 100 };
    private readonly Button resume = new Button { Content = "Продолжить", MinWidth = 100, Visibility = Visibility.Collapsed };
    private readonly Button cancel = new Button { Content = "Остановить", MinWidth = 100, IsEnabled = false };
    private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
    private readonly TextBlock maskSupport = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    private readonly DataGrid results = CreateGrid();
    private readonly SeasonalityDetails detail = new SeasonalityDetails();
    private readonly StackPanel options = new StackPanel();
    private CancellationTokenSource activeRun;
    private PendingSeasonality pending;
    private bool closeAfterStop;
    private bool updatingPeriod;
    private bool updatingMaskSupport;
    private SeasonalityKeyword[] keywords;
    private readonly GroupChoice activeGroup;

    internal SeasonalityWindow(IProjectManager project, SimpleClientProvider provider,
        Func<Task> refreshFrequencies = null, int[] activeGroupIds = null, string activeGroupName = null,
        string regionPreferences = null, Action refreshSeasonality = null)
    {
        this.provider = provider;
        this.refreshFrequencies = refreshFrequencies;
        this.refreshSeasonality = refreshSeasonality;
        if (regionPreferences != null)
            regions.Remember(this, regionPreferences);
        store = new SeasonalityStore(project);
        frequencyStore = new XmlRiverFrequencyStore(project);
        var activeIds = (activeGroupIds ?? new int[0]).Distinct().Select(id => (long)id).ToArray();
        if (activeIds.Length == 0)
            activeGroup = new GroupChoice("Выбери группу", activeIds);
        else if (activeIds.Length > 1)
            activeGroup = new GroupChoice("Активная мультигруппа (" + activeIds.Length + " групп)", activeIds);
        else
            activeGroup = new GroupChoice(string.IsNullOrWhiteSpace(activeGroupName) ? "Активная группа" :
                "Активная: " + activeGroupName, activeIds);
        Title = ExistingXmlRiverMenu.Caption.ToUpperInvariant();
        Width = 1080;
        Height = 670;
        MinWidth = 720;
        MinHeight = 490;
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
        options.Children.Add(Row("Фразы", rowsMode, "Группа", groups));
        options.Children.Add(Row("Период", periodPreset, "Группировка", grouping, "С", start, "По", end));
        options.Children.Add(Row("Регион", regions, "Устройства", devices[0], devices[1], devices[2]));
        masks[3].Content = "Своя маска";
        options.Children.Add(Row("Маски", masks[0], masks[1], masks[2], masks[3], customMask));
        options.Children.Add(maskSupport);
        options.Children.Add(Row(updateFrequencyColumns));
        controls.Children.Add(Row(run, resume, cancel));
        controls.Children.Add(status);

        root.Children.Add(detail.WithResults(results));
        var frame = new DockPanel();
        var title = new WordstatTitleBar(this);
        DockPanel.SetDock(title, Dock.Top);
        frame.Children.Add(title);
        frame.Children.Add(root);
        Content = WordstatTitleBar.Frame(frame);

        Column(results, "Запуск", "CollectedAt");
        Column(results, "Фраза", "Phrase");
        Column(results, "Группа", "Group");
        Column(results, "Маска", "MaskDisplay");
        Column(results, "С", "Start");
        Column(results, "По", "End");
        Column(results, "Регионы", "RegionNames");
        Column(results, "Устройства", "Devices");
        Column(results, "Итого", "Total");
        Column(results, "Покрытие", "Coverage");

        ApplyPeriodPreset();
        periodPreset.SelectionChanged += (sender, args) =>
        {
            ApplyPeriodPreset(true);
            UpdateEstimate();
        };
        grouping.SelectionChanged += (sender, args) => UpdateEstimate();
        start.SelectedDateChanged += (sender, args) =>
        {
            if (periodPreset.SelectedIndex == 1)
                ApplyPeriodPreset();
        };
        LoadRows();
        results.ItemsSource = store.Read();
        pending = store.Pending();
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
        resume.Click += async (sender, args) => await RunJob(pending, true);
        cancel.Click += (sender, args) => activeRun.Cancel();
        Closing += OnClosing;
    }

    private void ApplyPeriodPreset(bool chooseDefaultMonth = false)
    {
        if (updatingPeriod)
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
            if (preset == 4)
            {
                var today = now.Date;
                grouping.SelectedIndex = 2;
                start.SelectedDate = today.AddDays(-60);
                end.SelectedDate = today.AddDays(-1);
                return;
            }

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
        get { return rowsMode.SelectedIndex == 2; }
    }

    private void LoadRows()
    {
        var selectedGroup = groups.SelectedItem as GroupChoice;
        bool allPhrases = rowsMode.SelectedIndex == 1;
        keywords = (MissingOnly ? store.WithMissingFrequencies() : store.Keywords(!allPhrases)).ToArray();
        var availableGroups = keywords.GroupBy(kw => kw.GroupId).Select(group => group.First()).ToArray();
        var choices = new[]
        {
            activeGroup,
            new GroupChoice(allPhrases ? "Все группы" :
                MissingOnly ? "Все группы с пустыми частотами" : "Все группы с отмеченными строками", null)
        }.Concat(availableGroups
            .Where(group => activeGroup.Ids.Length != 1 || activeGroup.Ids[0] != group.GroupId)
            .Select(group => new GroupChoice(group.Group + " (" + group.GroupId + ")", new[] { group.GroupId }))).ToList();
        var choiceToKeep = selectedGroup == null ? activeGroup : choices.FirstOrDefault(choice =>
            selectedGroup.Ids == null ? choice.Ids == null :
            choice.Ids != null && choice.Ids.SequenceEqual(selectedGroup.Ids));
        if (choiceToKeep == null)
        {
            choiceToKeep = selectedGroup;
            choices.Add(choiceToKeep);
        }
        groups.ItemsSource = choices;
        groups.SelectedItem = choiceToKeep;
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
        return Enumerable.Range(0, masks.Length).Where(i => masks[i].IsChecked == true && masks[i].IsEnabled)
            .Select(i => new KeyValuePair<int, string>(i, MaskAt(i))).ToArray();
    }

    private string MaskAt(int index)
    {
        return index == 3 ? customMask.Text.Trim() : SeasonalityMasks.Defaults[index];
    }

    private string SelectedGrouping()
    {
        return new[] { "month", "week", "day" }[grouping.SelectedIndex];
    }

    private void UpdateMaskSupport()
    {
        bool monthlyOrWeekly = periodPreset.SelectedIndex != 0 && SelectedGrouping() != "day";
        const string hint = "В динамике за месяцы и недели Вордстат учитывает только оператор +. Для остальных операторов выбери «Свой период» и «Дни».";
        for (int i = 0; i < masks.Length; i++)
        {
            bool supported = !monthlyOrWeekly || SeasonalityMasks.SupportsDynamics(MaskAt(i), SelectedGrouping());
            if (!supported && !hiddenMaskChoices[i].HasValue)
            {
                hiddenMaskChoices[i] = masks[i].IsChecked == true;
                masks[i].IsChecked = false;
            }
            else if (supported && hiddenMaskChoices[i].HasValue)
            {
                masks[i].IsChecked = hiddenMaskChoices[i].Value;
                hiddenMaskChoices[i] = null;
            }
            masks[i].IsEnabled = supported;
            masks[i].ToolTip = supported ? null : hint;
        }
        maskSupport.Text = hint;
        maskSupport.Visibility = monthlyOrWeekly ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEstimate()
    {
        if (updatingMaskSupport)
            return;
        updatingMaskSupport = true;
        try { UpdateMaskSupport(); }
        finally { updatingMaskSupport = false; }
        var rows = SelectedKeywords();
        var selectedMasks = SelectedMasks();
        int selectedFields = selectedMasks.Aggregate(0, (bits, mask) => bits | (1 << mask.Key));
        bool missing = MissingOnly;
        int eligibleRows = missing ? rows.Count(row => (row.MissingFrequencyFields & selectedFields) != 0) : rows.Length;
        long count = missing
            ? rows.Sum(row => (long)selectedMasks.Where(mask => (row.MissingFrequencyFields & (1 << mask.Key)) != 0)
                .Select(mask => mask.Value).Distinct(StringComparer.Ordinal).Count())
            : (long)rows.Length * selectedMasks.Select(mask => mask.Value).Distinct(StringComparer.Ordinal).Count();
        run.IsEnabled = activeRun == null && eligibleRows > 0 && selectedMasks.Length > 0;
        resume.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
        resume.IsEnabled = activeRun == null && pending != null;
        decimal estimatedCost = count * 25m / 1000m;
        status.Text = "Фраз к обработке: " + eligibleRows + ". Масок: " + selectedMasks.Length +
            ". Запросов к XMLRiver: до " + count +
            ". Стоимость: до " + estimatedCost.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) +
            " ₽. Примерное время — " + CollectionTime.Estimate(count) +
            ". Ставка 25 ₽ за 1000 запросов, без учёта повторов при ошибках.";
        if (pending != null)
        {
            int total = pending.Job.Work().Count();
            status.Text = "Есть прерванный сбор. " + MaskProgress(pending.Progress.Next, total) +
                " До завершения примерно " + CollectionTime.Estimate(total - pending.Progress.Next) +
                ". Новый сбор. " + status.Text;
        }
    }

    private async void RunClicked(object sender, RoutedEventArgs args)
    {
        SeasonalityPeriod period;
        string regionList;
        string deviceList;
        var selectedMasks = SelectedMasks();
        bool missing = MissingOnly;
        bool previousMonth = periodPreset.SelectedIndex == 0;
        bool updateTable = updateFrequencyColumns.IsChecked == true;
        SeasonalityKeyword[] rows = SelectedKeywords();
        try
        {
            if (!start.SelectedDate.HasValue || !end.SelectedDate.HasValue)
                throw new ArgumentException("Укажи обе даты.");
            period = new SeasonalityPeriod(SelectedGrouping(), start.SelectedDate.Value, end.SelectedDate.Value);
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

        if (pending != null && MessageBox.Show(this, "Заменить прерванное задание новым? Собранные результаты останутся в проекте.",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var collectionRun = new SeasonalityRun();
        var masks = new string[SeasonalityMasks.Defaults.Length];
        foreach (var mask in selectedMasks)
            masks[mask.Key] = mask.Value;
        var next = new PendingSeasonality(new SeasonalityJob
        {
            RunId = collectionRun.Id, StartedAt = collectionRun.StartedAt,
            Grouping = period.Grouping, Start = SeasonalitySeries.DateKey(period.Start), End = SeasonalitySeries.DateKey(period.End),
            Regions = regionList, Devices = deviceList, PreviousMonth = previousMonth, UpdateTable = updateTable,
            MissingOnly = missing, Rows = rows, Masks = masks
        }, new SeasonalityProgress());
        try
        {
            store.StartJob(next, pending == null ? null : pending.Job.RunId);
            pending = next;
        }
        catch (Exception error)
        {
            Program.Log("seasonality job creation failed type=" + error.GetType().Name);
            status.Text = "Не удалось сохранить задание.";
            return;
        }
        await RunJob(next, false);
    }

    private async Task RunJob(PendingSeasonality task, bool continuing)
    {
        if (task == null || activeRun != null)
            return;
        activeRun = new CancellationTokenSource();
        options.IsEnabled = false;
        run.IsEnabled = false;
        resume.IsEnabled = false;
        cancel.IsEnabled = true;
        status.Text = "Запрашиваю данные Wordstat…";
        var progress = new Progress<string>(message => { if (activeRun != null) status.Text = message; });
        var sinceRefresh = new Stopwatch();
        bool pendingRefresh = false;
        Action rowSaved = () =>
        {
            pendingRefresh = true;
            if (refreshFrequencies == null || (sinceRefresh.IsRunning && sinceRefresh.ElapsedMilliseconds < 1000))
                return;
            var refresh = Dispatcher.InvokeAsync<Task<bool>>(RefreshFrequencyTable, DispatcherPriority.Background);
            pendingRefresh = !refresh.Task.Unwrap().GetAwaiter().GetResult();
            sinceRefresh.Restart();
        };
        string outcome;
        try
        {
            outcome = await Task.Run(() => Collect(task, continuing, progress,
                task.Job.UpdateTable ? rowSaved : null, activeRun.Token));
        }
        catch (OperationCanceledException)
        {
            outcome = "Сбор остановлен. Уже записанные значения сохранены.";
        }
        catch (ProviderException error)
        {
            outcome = "XMLRiver остановил сбор. Код ошибки: " + error.Code + ". Уже записанные ряды сохранены.";
        }
        catch (ArgumentException error)
        {
            outcome = error.Message;
        }
        catch (Exception error)
        {
            outcome = "Сбор остановлен: " + error.GetType().Name + ".";
            Program.Log("seasonality batch failed type=" + error.GetType().Name);
        }
        cancel.IsEnabled = false;
        try
        {
            if (pendingRefresh && refreshFrequencies != null && !await RefreshFrequencyTable())
                outcome += " Не удалось обновить таблицу Key Collector.";
            pending = store.Pending();
            if (MissingOnly)
                LoadRows();
            results.ItemsSource = store.Read();
            if (refreshSeasonality != null)
                refreshSeasonality();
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
        if (closeAfterStop)
        {
            Close();
            return;
        }
        UpdateEstimate();
        status.Text = outcome + " " + status.Text;
    }

    private async Task<bool> RefreshFrequencyTable()
    {
        try
        {
            await refreshFrequencies();
            return true;
        }
        catch (Exception error)
        {
            Program.Log("frequency table refresh failed type=" + error.GetType().Name);
            return false;
        }
    }

    internal string Collect(PendingSeasonality task, bool continuing, IProgress<string> progress,
        Action frequencySaved, CancellationToken token, Func<string, SeasonalityPeriod, CancellationToken, SeasonalitySeries> fetch = null)
    {
        var job = task.Job;
        var checkpoint = task.Progress;
        var period = job.SavedPeriod();
        var requestPeriod = period.AvailableForRequest(DateTime.UtcNow.AddHours(3).Date);
        if (requestPeriod == null)
            throw new ArgumentException("Даты прерванного сбора вышли за пределы доступных 60 дней. Выбери новый период.");
        if (job.PreviousMonth && period.Start != XmlRiverFrequencyStore.CurrentMonth().AddMonths(-1))
            throw new ArgumentException("С момента запуска сменился предыдущий месяц. Для этого периода создай новый сбор.");

        var run = store.BeginRun(job.RunId, job.StartedAt);
        int expectedPeriods = period.Dates().Count();
        var workItems = job.Work();
        int total = workItems.Count();
        bool recoverFirst = continuing;
        foreach (var work in workItems.Skip(checkpoint.Next))
        {
            token.ThrowIfCancellationRequested();
            var row = work.Row;
            var recovered = recoverFirst ? store.ReadRunSeries(run.Id, row, work.Mask) : null;
            recoverFirst = false;
            bool tableUpdated = false;
            try
            {
                if (!store.IsCurrentKeyword(row))
                    throw new System.IO.InvalidDataException("Фраза изменилась или недоступна.");
                string query = SeasonalityMasks.Build(row.Phrase, work.Mask);
                var series = recovered;
                if (series == null)
                {
                    if (!job.PreviousMonth)
                        ValidateDynamicsQuery(query, period);
                    series = fetch == null ? FetchJobSeries(job, query, requestPeriod, token) : fetch(query, requestPeriod, token);
                    if (!ReferenceEquals(period, requestPeriod))
                        series = series.Within(period);
                    series = store.CompleteFromHistory(row, work.Mask, query, period, job.Regions, job.Devices, series);
                    if (!store.Save(run, row, work.Mask, query, period, job.Regions, job.Devices, series))
                        throw new System.IO.InvalidDataException("Фраза изменилась или недоступна.");
                }

                bool incomplete = series.Values.Count != expectedPeriods;
                if (incomplete)
                    checkpoint.Incomplete++;
                if (job.UpdateTable)
                {
                    if (series.Values.Count != 0 && period.Grouping != "week" &&
                        UpdateFrequencyArchive(row, work.Mask, work.Slots, query, job.Regions, job.Devices, period, series))
                    {
                        checkpoint.UpdatedFields += work.Slots.Length;
                        if (incomplete)
                            checkpoint.PartialFields += work.Slots.Length;
                        tableUpdated = true;
                    }
                    else
                        checkpoint.SkippedFields += work.Slots.Length;
                }
            }
            catch (ProviderException error)
            {
                if (IsGlobalProviderFailure(error.Code))
                    throw;
                checkpoint.Failed++;
                Program.Log("seasonality request failed keywordId=" + row.Id + " providerCode=" + error.Code);
            }
            catch (System.IO.InvalidDataException)
            {
                checkpoint.Failed++;
                Program.Log("seasonality response or phrase invalid keywordId=" + row.Id);
            }

            checkpoint.Next++;
            store.SaveProgress(task);
            if (tableUpdated && frequencySaved != null)
                frequencySaved();
            if (checkpoint.Next % 12 == 0)
                progress.Report(MaskProgress(checkpoint.Next, total) + " Ошибок: " + checkpoint.Failed + ".");
        }
        store.FinishJob(job.RunId);
        string summary = MaskProgress(checkpoint.Next, total) + " С пропусками: " + checkpoint.Incomplete +
            ". Ошибок: " + checkpoint.Failed + ".";
        if (!ReferenceEquals(period, requestPeriod))
            summary += " Для оставшихся масок запрошены только ещё доступные даты.";
        return !job.UpdateTable ? summary :
            summary + " Обновлено ячеек частот: " + checkpoint.UpdatedFields + " (по неполным дневным рядам: " +
            checkpoint.PartialFields + "). Пропущено ячеек частот: " + checkpoint.SkippedFields + ".";
    }

    private static string MaskProgress(int processed, int total)
    {
        return "Проверено масок " + processed + " из " + total + ".";
    }

    private SeasonalitySeries FetchJobSeries(SeasonalityJob job, string query, SeasonalityPeriod period, CancellationToken token)
    {
        var client = provider.Client;
        return job.PreviousMonth
            ? SeasonalitySeries.FromMonth(period.Start, client.FetchFrequency(query, job.Regions, job.Devices, token).Value)
            : client.FetchSeasonality(query, job.Regions, job.Devices, period, token);
    }

    private bool UpdateFrequencyArchive(SeasonalityKeyword keyword, string mask, IEnumerable<int> slots, string query, string regions,
        string devices, SeasonalityPeriod period, SeasonalitySeries series)
    {
        if (period.Grouping == "day")
        {
            var oldest = XmlRiverFrequencyStore.CurrentMonth().AddMonths(-12);
            var latest = DateTime.UtcNow.AddHours(3).Date.AddDays(-1);
            return frequencyStore.SaveDays(keyword.Id, slots, query, regions, devices,
                store.ArchivedDays(keyword.Id, mask, query, regions, devices, oldest, latest), keyword);
        }
        return frequencyStore.SaveSeries(keyword.Id, slots, query, regions, devices, period, series, keyword);
    }


    private static void ValidateDynamicsQuery(string query, SeasonalityPeriod period)
    {
        if (period != null && !SeasonalityMasks.SupportsDynamics(query, period.Grouping))
            throw new System.IO.InvalidDataException("Выбранная детализация Вордстата не поддерживает операторы во фразе.");
    }

    private static bool IsGlobalProviderFailure(int code)
    {
        return code == 31 || code == 42 || code == 45 || code == 101 || code == 115 || code == 200 || code == 901;
    }

    private void ShowDetails()
    {
        var selected = results.SelectedItem as SavedSeasonality;
        detail.ShowSeries(selected);
    }

    private void OnClosing(object sender, CancelEventArgs args)
    {
        if (activeRun == null)
            return;
        args.Cancel = true;
        closeAfterStop = true;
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

    internal static DataGrid CreateGrid()
    {
        return new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
            EnableRowVirtualization = true, SelectionMode = DataGridSelectionMode.Single };
    }

    internal static void Column(DataGrid grid, string header, string binding)
    {
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(binding) });
    }
}
