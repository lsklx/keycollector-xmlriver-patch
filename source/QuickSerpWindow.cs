using System;
using System.Collections.Generic;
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
    private readonly QuickSerpProject project;
    private readonly SimpleClientProvider provider;
    private readonly Func<Task> refresh;
    private readonly SeasonalityStore keywords;
    private readonly HashSet<long> activeGroupIds;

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
    private readonly Button stop = new Button { Content = "Остановить", MinWidth = 105, IsEnabled = false, Margin = new Thickness(0, 0, 6, 0) };
    private readonly StackPanel options = new StackPanel();
    private readonly FrameworkElement domainRow;
    private readonly FrameworkElement languageRow;
    private readonly FrameworkElement siteRow;
    private CancellationTokenSource running;

    internal QuickSerpWindow(SeasonalityStore keywords, QuickSerpProject project, SimpleClientProvider provider,
        int[] groupIds, string groupName, Func<Task> refresh, string regionPreferences)
    {
        this.keywords = keywords;
        this.project = project;
        this.provider = provider;
        this.refresh = refresh;
        region.Remember(this, regionPreferences);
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
            Children = { stop, run }
        });
        Content = root;
        depth.SelectedIndex = 2;
        source.SelectionChanged += (sender, args) => UpdateSource();
        operation.SelectionChanged += (sender, args) => UpdateEstimate();
        depth.SelectionChanged += (sender, args) => UpdateEstimate();
        scope.SelectionChanged += (sender, args) => UpdateEstimate();
        run.Click += Run;
        stop.Click += (sender, args) => running.Cancel();
        Closing += (sender, args) =>
        {
            if (running != null)
            {
                args.Cancel = true;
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
        estimate.Text = string.Format(culture, "Фраз: {0:N0}  •  До {1:N0} запросов  •  До {2:0.00} ₽\nТариф: {3:0} ₽ за 1000 запросов. Повторные запросы при ошибках в оценку не входят.",
            count, (long)count * request.PageCount, request.Estimate(count), request.PricePerThousand);
        run.IsEnabled = count > 0 && running == null;
    }

    private async void Run(object sender, RoutedEventArgs args)
    {
        int completed = 0;
        int failed = 0;
        try
        {
            var request = Request(true);
            var rows = SelectedRows();
            if (rows.Length == 0)
                return;
            var client = provider.Client;
            running = new CancellationTokenSource();
            var token = running.Token;
            options.IsEnabled = run.IsEnabled = false;
            stop.IsEnabled = true;
            status.Text = "Сбор начат…";
            var progress = new Progress<string>(message => status.Text = message);
            await Task.Run(() =>
            {
                using (var parsing = project.Open())
                {
                    var write = project.Writer(parsing, request.TargetHost != null);
                    for (int i = 0; i < rows.Length; i += 2)
                    {
                        token.ThrowIfCancellationRequested();
                        var batch = rows.Skip(i).Take(2).Select(row => Task.Run(() =>
                        {
                            try { return QuickSerpResult.Collect(request, row.Phrase, client.FetchSerpPage, token); }
                            catch (ProviderException error)
                            {
                                if (error.Code != 2)
                                    throw;
                                return null;
                            }
                        }, token)).ToArray();
                        Task.WhenAll(batch).GetAwaiter().GetResult();
                        for (int j = 0; j < batch.Length; j++)
                        {
                            token.ThrowIfCancellationRequested();
                            var result = batch[j].Result;
                            if (result == null)
                            {
                                failed++;
                                continue;
                            }
                            write(rows[i + j], result);
                            completed++;
                        }
                        ((IProgress<string>)progress).Report("Сохранено фраз: " + completed + " из " + rows.Length);
                    }
                }
            }, token);
            status.Text = "Сохранено фраз: " + completed + (failed == 0 ? "." : ". Пустых запросов: " + failed + ".");
        }
        catch (OperationCanceledException)
        {
            status.Text = "Сбор остановлен. Сохранено фраз: " + completed + ".";
        }
        catch (ArgumentException error)
        {
            status.Text = running == null ? error.Message : "Сбор прерван. Сохранено фраз: " + completed + ".";
        }
        catch (ProviderException error)
        {
            status.Text = "XMLRiver вернул ошибку " + error.Code + ". Сохранено фраз: " + completed + ".";
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver quick SERP stopped type=" + error.GetType().Name);
            status.Text = "Сбор прерван (" + error.GetType().Name + "). Сохранено фраз: " + completed + ".";
        }
        if (running != null)
        {
            try
            {
                if (completed > 0)
                    await refresh();
            }
            catch (Exception error)
            {
                Program.Log("XMLRiver quick SERP refresh failed type=" + error.GetType().Name);
            }
            finally
            {
                running.Dispose();
                running = null;
            }
        }
        options.IsEnabled = true;
        stop.IsEnabled = false;
        UpdateEstimate();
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
