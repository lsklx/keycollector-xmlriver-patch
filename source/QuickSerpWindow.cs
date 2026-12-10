using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed class QuickSerpWindow : Window
{
    private const decimal LiveReferenceSecondsPerRequest = 131m / 24m;
    private readonly QuickSerpProject project;
    private readonly SimpleClientProvider provider;
    private readonly Func<Task> refresh;
    private readonly Func<bool> writeSecondaryData;
    private readonly SeasonalityStore keywords;
    private readonly QuickSerpJobStore jobs;
    private readonly HashSet<long> activeGroupIds;
    private readonly Dictionary<QuickSerpSource, decimal> timings;

    private readonly ComboBox source = Choices("Яндекс XML (Search API)", "Яндекс — живая выдача");
    private readonly ComboBox operation = Choices("Собрать топ", "Проверить позиции сайта");
    private readonly ComboBox depth = Choices(10, 20, 30, 50, 100);
    private readonly ComboBox scope;
    private readonly RegionPicker region = new RegionPicker(false);
    private readonly ComboBox domain = Choices("Из настроек XMLRiver", "ru", "com", "ua", "com.tr", "by", "kz");
    private readonly ComboBox device = Choices("Компьютеры", "Телефоны");
    private readonly TextBox language = new TextBox { MaxLength = 12 };
    private readonly TextBox site = new TextBox();
    private readonly CheckBox subdomains = new CheckBox { Content = "Учитывать поддомены", IsChecked = true };
    private readonly TextBlock estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) };
    private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Button run = new Button { Content = "Собрать", MinWidth = 105 };
    private readonly Button resume = new Button { Content = "Продолжить", MinWidth = 105, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button stop = new Button { Content = "Остановить", MinWidth = 105, IsEnabled = false, Margin = new Thickness(0, 0, 6, 0) };
    private readonly StackPanel options = new StackPanel();
    private readonly FrameworkElement domainRow;
    private readonly FrameworkElement languageRow;
    private readonly FrameworkElement siteRow;
    private CancellationTokenSource running;
    private PendingQuickSerp pending;
    private int cachedPages;
    private bool closeAfterStop;

    internal QuickSerpWindow(SeasonalityStore keywords, QuickSerpJobStore jobs, QuickSerpProject project, SimpleClientProvider provider,
        int[] groupIds, string groupName, Func<Task> refresh, string regionPreferences, Func<bool> writeSecondaryData = null,
        string sitePreferences = null)
    {
        this.keywords = keywords;
        this.jobs = jobs;
        this.project = project;
        this.provider = provider;
        this.refresh = refresh;
        this.writeSecondaryData = writeSecondaryData;
        timings = jobs.ReadTimings();
        LoadPending();
        region.Remember(this, regionPreferences);
        if (pending != null && pending.Job.TargetHost != null)
            site.Text = pending.Job.TargetHost;
        if (sitePreferences != null)
            ToolPreference.Remember(this, sitePreferences, text => site.Text = QuickSerpRequest.NormalizeTargetHost(text) ?? "",
                () => QuickSerpRequest.NormalizeTargetHost(site.Text) ?? "");
        activeGroupIds = new HashSet<long>((groupIds ?? new int[0]).Select(id => (long)id));
        scope = Choices(string.IsNullOrWhiteSpace(groupName) ? "Активная группа" : "Активная: " + groupName, "Весь проект");

        Title = "БЫСТРЫЙ СБОР ВЫДАЧИ И ПОЗИЦИЙ";
        Width = 580;
        MinWidth = 525;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.Height;
        if (!SystemParameters.HighContrast)
        {
            Background = new SolidColorBrush(Color.FromRgb(245, 246, 248));
            foreach (var type in new[] { typeof(ComboBox), typeof(TextBox) })
            {
                var style = new Style(type, TryFindResource(type) as Style);
                style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
                Resources[type] = style;
            }
        }
        var root = new DockPanel();
        var title = new WordstatTitleBar(this);
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        var body = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(body);
        body.Children.Add(options);
        options.Children.Add(Row("Источник", source));
        options.Children.Add(Row("Что собрать", operation));
        options.Children.Add(Row("Глубина поиска", depth));
        options.Children.Add(Row("Отмеченные фразы", scope));
        options.Children.Add(Row("Регион", region));
        options.Children.Add(Row("Устройство", device));
        domainRow = Row("Домен Яндекса", domain);
        languageRow = Row("Язык выдачи", language);
        siteRow = Row("Домен сайта", new StackPanel { Children = { site, subdomains } });
        AutomationProperties.SetName(site, "Домен сайта");
        language.ToolTip = "Оставь пустым для настроек XMLRiver или укажи код языка, например ru.";
        options.Children.Add(domainRow);
        options.Children.Add(languageRow);
        options.Children.Add(siteRow);
        body.Children.Add(estimate);
        body.Children.Add(status);
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { stop, resume, run }
        });
        Content = WordstatTitleBar.Frame(root);
        depth.SelectedIndex = 2;
        source.SelectionChanged += (sender, args) => UpdateSource();
        operation.SelectionChanged += (sender, args) => UpdateEstimate();
        depth.SelectionChanged += (sender, args) => UpdateEstimate();
        scope.SelectionChanged += (sender, args) => UpdateEstimate();
        run.Click += Run;
        resume.Click += async (sender, args) => await RunJob(pending);
        stop.Click += (sender, args) => running.Cancel();
        Closing += (sender, args) =>
        {
            if (running != null)
            {
                args.Cancel = true;
                closeAfterStop = true;
                running.Cancel();
            }
        };
        UpdateSource();
    }

    private void UpdateSource()
    {
        bool live = source.SelectedIndex == 1;
        int index = Math.Min(device.SelectedIndex, live ? 2 : 1);
        device.ItemsSource = live ? new[] { "Компьютеры", "Телефоны", "Планшеты" } : new[] { "Компьютеры", "Телефоны" };
        device.SelectedIndex = Math.Max(0, index);
        domainRow.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        languageRow.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        UpdateEstimate();
    }

    private SeasonalityKeyword[] SelectedRows()
    {
        return keywords.Keywords().Where(row => scope.SelectedIndex == 1 || activeGroupIds.Contains(row.GroupId)).ToArray();
    }

    private QuickSerpRequest Request(bool start)
    {
        bool live = source.SelectedIndex == 1;
        string lang = live && start ? language.Text.Trim() : "";
        if (lang.Any(c => !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-')))
            throw new ArgumentException("Укажи код языка, например ru.");
        string target = start && operation.SelectedIndex == 1 ? site.Text.Trim() : "";
        if (start && operation.SelectedIndex == 1 && target.Length == 0)
            throw new ArgumentException("Укажи домен сайта для проверки позиций.");
        return new QuickSerpRequest(live ? QuickSerpSource.YandexLive : QuickSerpSource.YandexXml,
            (int)depth.SelectedItem, start ? region.GetRegionList() : "",
            live && domain.SelectedIndex > 0 ? (string)domain.SelectedItem : "", lang,
            new[] { "desktop", "mobile", "tablet" }[device.SelectedIndex], target, subdomains.IsChecked == true);
    }

    private void UpdateEstimate()
    {
        siteRow.Visibility = operation.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        int count = SelectedRows().Length;
        var request = Request(false);
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        estimate.Text = string.Format(culture, "Фраз: {0:N0}  •  До {1:N0} запросов  •  До {2:0.00} ₽\nПримерное время — {3}. Тариф: {4:0} ₽ за 1000 запросов.",
            count, request.RequestCount(count), request.Estimate(count), EstimateTime(request.Source, request.RequestCount(count)),
            request.PricePerThousand);
        if (pending != null)
        {
            var saved = pending.Job.Request();
            int remaining = pending.Job.Rows.Length - pending.Next;
            long requests = Math.Max(0, saved.RequestCount(remaining) - cachedPages);
            estimate.Text = "Прерванный сбор. Осталось фраз: " + remaining + ". До " + requests +
                " запросов. Примерно " + EstimateTime(saved.Source, requests) + ".\nНовый сбор. " + estimate.Text;
        }
        run.IsEnabled = count > 0 && running == null;
        resume.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
        resume.IsEnabled = pending != null && running == null;
    }

    private string EstimateTime(QuickSerpSource mode, long requests)
    {
        decimal seconds;
        if (timings.TryGetValue(mode, out seconds))
            return CollectionTime.Estimate(requests, seconds);
        return mode == QuickSerpSource.YandexLive
            ? CollectionTime.Estimate(requests, LiveReferenceSecondsPerRequest)
            : CollectionTime.Estimate(requests) + " (ориентир по сбору частот)";
    }

    private void LoadPending()
    {
        pending = jobs.Pending();
        cachedPages = pending == null ? 0 : jobs.CachedPageCount(pending.Job.Id);
    }

    private async void Run(object sender, RoutedEventArgs args)
    {
        if (running != null)
            return;
        QuickSerpRequest request;
        try
        {
            request = Request(true);
        }
        catch (ArgumentException error)
        {
            status.Text = error.Message;
            return;
        }
        var rows = SelectedRows();
        if (rows.Length == 0)
            return;
        if (pending != null && MessageBox.Show(this, "Заменить прерванное задание новым? Сохранённые результаты останутся в проекте.",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var next = new PendingQuickSerp(QuickSerpJob.Create(request, rows));
        try
        {
            jobs.Start(next, pending == null ? null : pending.Job.Id);
            pending = next;
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver quick SERP job creation failed type=" + error.GetType().Name);
            status.Text = "Не удалось сохранить задание.";
            return;
        }
        await RunJob(next);
    }

    private async Task RunJob(PendingQuickSerp task)
    {
        if (task == null || running != null)
            return;
        int savedBefore = task.Saved;
        var elapsed = new Stopwatch();
        int fetchedPages = 0;
        bool measure = false;
        running = new CancellationTokenSource();
        var token = running.Token;
        options.IsEnabled = run.IsEnabled = resume.IsEnabled = false;
        stop.IsEnabled = true;
        status.Text = "Сбор начат…";
        IProgress<int> progress = new Progress<int>(saved => status.Text = "Сохранено фраз: " + saved + " из " + task.Job.Rows.Length);
        try
        {
            var client = provider.Client;
            bool positions = task.Job.TargetHost != null;
            bool secondaryData = positions && writeSecondaryData != null && writeSecondaryData();
            await Task.Run(() =>
            {
                using (var parsing = project.Open())
                {
                    var write = project.Writer(parsing, positions, secondaryData);
                    elapsed.Start();
                    try
                    {
                        QuickSerpJobRunner.Collect(jobs, task, keywords.IsCurrentKeyword, write, (request, query, page, cancellation) =>
                        {
                            var result = client.FetchSerpPage(request, query, page, cancellation);
                            Interlocked.Increment(ref fetchedPages);
                            return result;
                        }, progress.Report, token);
                    }
                    finally
                    {
                        elapsed.Stop();
                    }
                }
            }, token);
            measure = true;
            status.Text = "Сохранено фраз: " + task.Saved + (task.Failed == 0 ? "." : ". Пропущено фраз: " + task.Failed + ".");
        }
        catch (OperationCanceledException)
        {
            measure = true;
            status.Text = "Сбор остановлен. Сохранено фраз: " + task.Saved + ".";
        }
        catch (ProviderException error)
        {
            status.Text = "XMLRiver вернул ошибку " + error.Code + ". Сохранено фраз: " + task.Saved + ".";
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver quick SERP stopped type=" + error.GetType().Name);
            status.Text = "Сбор прерван (" + error.GetType().Name + "). Сохранено фраз: " + task.Saved + ".";
        }
        stop.IsEnabled = false;
        if (measure && fetchedPages >= 4 && elapsed.Elapsed.TotalSeconds >= 1)
            RememberTiming(task.Job.Source, (decimal)elapsed.Elapsed.TotalSeconds / fetchedPages);
        try
        {
            LoadPending();
            if (task.Saved > savedBefore)
                await refresh();
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver quick SERP refresh failed type=" + error.GetType().Name);
            status.Text += " Не удалось обновить данные окна.";
        }
        finally
        {
            running.Dispose();
            running = null;
            options.IsEnabled = true;
        }
        if (closeAfterStop)
        {
            Close();
            return;
        }
        UpdateEstimate();
    }

    private void RememberTiming(QuickSerpSource mode, decimal seconds)
    {
        timings[mode] = seconds;
        try { jobs.SaveTiming(mode, seconds); }
        catch (Exception error) { Program.Log("XMLRiver quick SERP timing write failed type=" + error.GetType().Name); }
    }

    private static ComboBox Choices(params object[] entries)
    {
        return new ComboBox { ItemsSource = entries, SelectedIndex = 0 };
    }

    private static FrameworkElement Row(string label, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var name = new Label { Content = label, Width = 145, Padding = new Thickness(0, 3, 6, 3) };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        row.Children.Add(control);
        if (control is Control)
            AutomationProperties.SetLabeledBy(control, name);
        return row;
    }
}
