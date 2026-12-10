using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Castle.DynamicProxy;
using KeyCollector.Project;
using KeyCollector.SQL;

internal static class Verify
{
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out uint color, int size);

    [STAThread]
    private static void Main(string[] args)
    {
        string installation = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
        {
            string name = new AssemblyName(request.Name).Name + ".dll";
            foreach (string folder in new[] { "Common", "Modules", "" })
            {
                string path = Path.Combine(installation, folder, name);
                if (File.Exists(path))
                    return Assembly.LoadFrom(path);
            }
            return null;
        };
        Environment.SetEnvironmentVariable("PATH", Path.Combine(installation, "Common") + ";" + Environment.GetEnvironmentVariable("PATH"));
        Check(args[1]);
        Console.WriteLine("OK: native region catalog and mapping, four masks, month/week/day ranges, GET encoding, offline XMLRiver parsing, rejection of API errors, project storage, window palette and initialization.");
    }

    private static void Check(string work)
    {
        const string phrase = "купить станок";
        const string ordered = "\"[!купить !станок]\"";
        Assert(SeasonalityMasks.Defaults.Select(mask => SeasonalityMasks.Build(phrase, mask))
            .SequenceEqual(new[] { phrase, "\"купить станок\"", "\"!купить !станок\"", ordered }), "mask expansion");
        Assert(SeasonalityMasks.Build("  купить  станок ", "[QUERY]") == "[купить станок]", "custom mask");
        var regions = RegionPicker.Catalog();
        var moscow = regions.Single(region => region.Id == 213);
        var petersburg = regions.Single(region => region.Id == 2);
        Assert(regions.Length > 100 && regions[0].Id == 0 && moscow.Name == "Москва" && petersburg.Name == "Санкт-Петербург",
            "native region directory");
        Assert(RegionPicker.FormatRegions(moscow.Name, moscow, new RegionPicker.Entry[0]) == "213", "select region by name");
        Assert(RegionPicker.FormatRegions(petersburg.Name, petersburg, new[] { moscow }) == "213,2", "multi-region selection");
        Assert(RegionPicker.FormatRegions("2,213", null, new[] { moscow }) == "213,2", "legacy ID entry and deduplication");
        Assert(RegionPicker.FormatRegions(regions[0].Name, regions[0], new RegionPicker.Entry[0]) == "", "all regions");
        Throws<ArgumentException>(() => RegionPicker.FormatRegions("Неизвестный регион", null, new RegionPicker.Entry[0]));
        CheckRegionPreferences(work);
        var tops = WordstatData.Parse("{\"associations\":[{\"isAssociations\":true,\"value\":\"10072\",\"text\":\"дядя вова +мы +с +тобой\"}]," +
            "\"popular\":[{\"isAssociations\":false,\"value\":\"20\",\"text\":\"вовочка дюймовочкин\"}]}");
        Assert(WordstatData.Page(tops.Associations, 1)["дядя вова +мы +с +тобой"] == 10072 &&
            WordstatData.Page(tops.Popular, 1)["вовочка дюймовочкин"] == 20, "top lists and plus operators");
        var annual = new SeasonalityPeriod("month", new DateTime(2025, 1, 1), new DateTime(2025, 12, 31));
        Assert(annual.Dates().Count() == 12, "12 months");
        Assert(new SeasonalityPeriod("week", new DateTime(2025, 1, 6), new DateTime(2025, 1, 26)).Dates().Count() == 3, "3 weeks");
        Assert(new SeasonalityPeriod("day", new DateTime(2025, 1, 6), new DateTime(2025, 1, 8)).Dates().Count() == 3, "3 days");
        Throws<ArgumentException>(() => new SeasonalityPeriod("month", new DateTime(2025, 1, 2), new DateTime(2025, 12, 31)));
        Throws<ArgumentException>(() => new SeasonalityPeriod("week", new DateTime(2025, 1, 7), new DateTime(2025, 1, 26)));
        Throws<ArgumentException>(() => new SeasonalityPeriod("day", new DateTime(2025, 1, 6), new DateTime(2025, 1, 7)));
        string url = "https://xmlriver.com/wordstat/new/json?user=fixture-user&key=fixture-key";
        CheckQuickSerp(url);
        Uri request = XmlRiverClient.BuildSeasonalityUri(url, ordered + " &", "213,2", "desktop", annual);
        var query = HttpUtility.ParseQueryString(request.Query);
        Assert(query["query"] == ordered + " &" && query["pagetype"] == "history" && query["period"] == "month", "GET structure");
        Assert(query["start"] == "01.01.2025" && query["end"] == "31.12.2025" && query["regions"] == "213,2" &&
            query["device"] == "desktop" && request.AbsoluteUri.Contains("%26"), "GET date, scope and encoding");
        var singleMonth = new SeasonalityPeriod("month", new DateTime(2025, 3, 1), new DateTime(2025, 3, 31));
        var padded = HttpUtility.ParseQueryString(XmlRiverClient.BuildSeasonalityUri(url, ordered, "", "", singleMonth).Query);
        Assert(padded["start"] == "01.01.2025" && padded["end"] == "31.03.2025" &&
            singleMonth.Dates().Count() == 1, "pad the XMLRiver range without changing the displayed month");
        var twoMonths = new SeasonalityPeriod("month", new DateTime(2025, 2, 1), new DateTime(2025, 3, 31));
        Assert(twoMonths.RequestStart == new DateTime(2025, 1, 1) && twoMonths.Dates().Count() == 2, "pad two-month range");

        var points = annual.Dates().Select((date, index) => new
        {
            startTimestamp = (long)(date.AddHours(-3) - new DateTime(1970, 1, 1)).TotalMilliseconds,
            absoluteValue = index.ToString()
        }).ToArray();
        string data = WordstatData.Json().Serialize(new { totalValue = 11, graph = new { isQueryInvalid = false, tableData = points } });
        var selectedMonth = SeasonalitySeries.Parse(data, singleMonth);
        Assert(selectedMonth.Values.Count == 1 && selectedMonth.Values["2025-03-01"] == 2, "keep only selected month from the response");
        string fixtures = Path.Combine(work, "fixtures");
        Directory.CreateDirectory(fixtures);
        File.WriteAllText(Path.Combine(fixtures, XmlRiverClient.FixtureName(ordered, "213,2", "desktop", "history:month:01.01.2025:31.12.2025")), data);
        var client = new XmlRiverClient(new Settings { UpstreamUrl = url, AllowLiveRequests = false, OfflineFixtureDirectory = fixtures });
        SeasonalitySeries actual = client.FetchSeasonality(ordered, "213,2", "desktop", annual, CancellationToken.None);
        Assert(actual.Values.Count == 12 && actual.Values["2025-01-01"] == 0 && actual.Values.Values.Sum() == 66, "monthly response, zero, sum");
        Throws<ProviderException>(() => SeasonalitySeries.Parse("{\"code\":101,\"error\":\"maintenance\"}", annual));
        var gap = SeasonalitySeries.Parse(WordstatData.Json().Serialize(new { totalValue = 11, graph = new { tableData = points.Skip(1).ToArray() } }), annual);
        Assert(!gap.Values.ContainsKey("2025-01-01"), "missing month differs from zero");
        Throws<InvalidDataException>(() => SeasonalitySeries.Parse(WordstatData.Json().Serialize(new { totalValue = 11, graph = new { tableData = points.Concat(points.Take(1)).ToArray() } }), annual));

        string connectionString = "Data Source=" + Path.Combine(work, "test-" + Guid.NewGuid().ToString("N") + ".db") +
            ";Version=3;Foreign Keys=True";
        using (var gate = new SemaphoreSlim(1))
        {
            var counter = new SyncDbConnectionsCounter();
            Func<DbConnectionProxy> open = () => new DbConnectionProxy(connectionString, gate, counter);
            using (var connection = open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"CREATE TABLE KeywordGroups(Id INTEGER PRIMARY KEY,Header TEXT,IsRemoved INTEGER,IsTrashBin INTEGER);
CREATE TABLE Keywords(Id INTEGER PRIMARY KEY,KeyText TEXT,GroupId INTEGER,IsLocked INTEGER,IsChecked INTEGER);
CREATE TABLE Module_YandexWordstat(KeywordId INTEGER PRIMARY KEY,BaseFrequency INTEGER,QuoteFrequency INTEGER,QuotePointFrequency INTEGER,CustomMaskFrequency INTEGER);
INSERT INTO KeywordGroups VALUES(1,'QA',0,0),(2,'Тест',1,0),(3,'Другая группа',0,0),(4,'Без отметок',0,0);
INSERT INTO Keywords VALUES(5,'купить станок',1,0,1),(6,'locked',1,1,1),(7,'removed',2,0,1),
(8,'unchecked',1,0,0),(9,'другая фраза',3,0,1);
INSERT INTO Module_YandexWordstat VALUES(5,0,2,1,NULL),(9,2,2,2,2);";
                command.ExecuteNonQuery();
            }
            var generator = new ProxyGenerator();
            var helper = generator.CreateInterfaceProxyWithoutTarget<ISQLProjectHelper>(new Stub("GetSyncConnection", () => open()));
            var project = generator.CreateInterfaceProxyWithoutTarget<IProjectManager>(new Stub("get_SQLProjectHelper", () => helper));
            var store = new SeasonalityStore(project);
            Assert(store.Read().Count == 0, "project without history");
            var marked = store.Marked();
            var keyword = marked.Single(row => row.GroupId == 1);
            Assert(marked.Count == 2 && keyword.Id == 5, "marked rows only");
            var missing = store.WithMissingFrequencies();
            Assert(missing.Count == 2 && missing.Single(value => value.Id == 5).MissingFrequencyFields == 8 &&
                missing.Single(value => value.Id == 8).MissingFrequencyFields == 15, "missing masks and explicit zero");
            Assert(store.Save(keyword, SeasonalityMasks.Defaults[3], ordered, annual, "213,2", "desktop", actual), "save");
            var saved = new SeasonalityStore(project).Read().Single();
            Assert(saved.Total == 66 && saved.Query == ordered && saved.Coverage == "12/12" && saved.Values["2025-01-01"] == 0, "persist full series");
            Assert(!store.Save(keyword, SeasonalityMasks.Defaults[3], ordered, annual, "213,2", "desktop", gap), "keep complete series");
            Assert(store.Read().Single().Total == 66, "incomplete update must keep previous complete series");
            Assert(store.Save(keyword, SeasonalityMasks.Defaults[3], ordered, annual, "2", "desktop", gap), "save incomplete scope");
            saved = store.Read().Single(item => item.Regions == "2");
            Assert(!saved.Total.HasValue && saved.Coverage == "11/12" && !saved.Values.ContainsKey("2025-01-01"), "no fabricated annual total");
            VerifyEstimate(new SeasonalityWindow(project, null, activeGroupIds: new[] { 1 }, activeGroupName: "QA"));
            VerifyEstimate(new SeasonalityWindow(project, null, true, activeGroupIds: new[] { 1 }, activeGroupName: "QA"));
            var emptyGroup = new SeasonalityWindow(project, null, activeGroupIds: new[] { 4 }, activeGroupName: "Без отметок");
            var emptyControls = DialogControls(emptyGroup);
            Assert(emptyControls.Children.OfType<TextBlock>().Single().Text.Contains("Запросов к XMLRiver: до 0. Стоимость: до 0 ₽"),
                "empty active group does not include other groups");
            emptyGroup.Close();
        }
    }

    private static void CheckRegionPreferences(string work)
    {
        string path = Path.Combine(work, "verify-region-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var picker = new RegionPicker(false);
            var window = new Window { Content = picker };
            picker.Remember(window, path);
            var selector = ((StackPanel)picker.Children[0]).Children.OfType<ComboBox>().Single();
            selector.SelectedItem = selector.Items.Cast<RegionPicker.Entry>().Single(entry => entry.Id == 213);
            window.Close();
            Assert(File.ReadAllText(path) == "213", "save selected SERP region on close");

            var reopened = new RegionPicker(false);
            var reopenedWindow = new Window { Content = reopened };
            reopened.Remember(reopenedWindow, path);
            var reopenedSelector = ((StackPanel)reopened.Children[0]).Children.OfType<ComboBox>().Single();
            Assert(reopened.GetRegionList() == "213" && ((RegionPicker.Entry)reopenedSelector.SelectedItem).Id == 213,
                "restore saved region as a catalog selection");
            reopenedSelector.SelectedIndex = 0;
            reopenedWindow.Close();
            Assert(File.ReadAllText(path) == "", "remember all regions");

            File.WriteAllText(path, "213,2");
            var multiple = new RegionPicker();
            var multipleWindow = new Window { Content = multiple };
            multiple.Remember(multipleWindow, path);
            Assert(multiple.GetRegionList() == "213,2" && ((WrapPanel)multiple.Children[1]).Children.Count == 1,
                "restore all saved regions and pinned choices");
            multipleWindow.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void CheckQuickSerp(string account)
    {
        var xml = new QuickSerpRequest(QuickSerpSource.YandexXml, 100, "213", "", "", "mobile", "", false);
        var live = new QuickSerpRequest(QuickSerpSource.YandexLive, 100, "213", "ru", "ru", "tablet", "example.ru", true);
        Assert(xml.PageCount == 1 && xml.Estimate(1000) == 28m, "Yandex Search API estimate");
        Assert(live.PageCount == 10 && live.Estimate(1000) == 250m, "live search estimate for ten pages");
        var xmlUrl = xml.BuildUri(account, "a & b", 0);
        var args = HttpUtility.ParseQueryString(xmlUrl.Query);
        Assert(xmlUrl.AbsolutePath == "/yandex/xml" && args["query"] == "a & b" && args["format"] == "xml" &&
            args["page"] == "0" && args["lr"] == "213" && args["groupby"].Contains("groups-on-page=100"), "Search API parameters");
        var liveUrl = live.BuildUri(account, "example", 9);
        args = HttpUtility.ParseQueryString(liveUrl.Query);
        Assert(liveUrl.AbsolutePath == "/search_yandex/xml" && args["page"] == "9" && args["groupby"] == "10" &&
            args["domain"] == "ru" && args["lang"] == "ru" && args["device"] == "tablet", "live search parameters");
        const string prefix = "<yandexsearch><response><found priority='all'>1000</found><results><grouping>";
        const string suffix = "</grouping></results></response></yandexsearch>";
        const string other = "<group><doc><url>https://unrelated.example.ru.evil.test/</url><title>Other</title></doc></group>";
        const string target = "<group><doc><url>https://shop.example.ru/</url><title>Example</title><contenttype>organic</contenttype></doc></group>";
        const string weather = "<group><doc><contenttype>weather</contenttype></doc></group>";
        int pages = 0;
        var result = QuickSerpResult.Collect(live, "example", (req, phrase, page, token) =>
        {
            pages++;
            var groups = page == 0 ? string.Concat(Enumerable.Repeat(other, 10)) : weather + target;
            return QuickSerpPage.Parse(prefix + groups + suffix, page * req.PageSize);
        }, CancellationToken.None);
        Assert(pages == 2 && result.Match.Position == 12 && result.DocsCount == 1000 && result.Items.Count == 11,
            "live pagination, special results, domain matching and early stop");
        Assert(QuickSerpPage.Parse("<yandexsearch><response><error code='15'/></response></yandexsearch>", 0).Slots == 0, "confirmed empty response");
        Throws<ProviderException>(() => QuickSerpPage.Parse("<yandexsearch><response><error code='110'/></response></yandexsearch>", 0));
        Throws<InvalidDataException>(() => QuickSerpPage.Parse("<html />", 0));
    }

    private static void VerifyEstimate(SeasonalityWindow window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        uint corners;
        if (DwmGetWindowAttribute(handle, 33, out corners, sizeof(uint)) == 0)
        {
            Assert(corners == 1, "square native window corners");
            Console.WriteLine("DWM corners: square.");
        }
        if (!SystemParameters.HighContrast)
        {
            Assert(((SolidColorBrush)window.Background).Color == Color.FromRgb(245, 246, 248), "dialog background");
            var fieldStyle = (Style)window.Resources[typeof(ComboBox)];
            var background = fieldStyle.Setters.OfType<Setter>().Single(setter => setter.Property == Control.BackgroundProperty);
            Assert(((SolidColorBrush)background.Value).Color == Colors.White, "white fields");
            var title = (WordstatTitleBar)((DockPanel)window.Content).Children[0];
            Assert(((SolidColorBrush)title.Background).Color == Color.FromRgb(89, 131, 213), "blue title bar");
            var buttons = ((StackPanel)title.Children[0]).Children.OfType<Button>().ToArray();
            Assert(buttons.Select(AutomationProperties.GetName).SequenceEqual(new[] { "Свернуть", "Развернуть", "Закрыть" }),
                "accessible window controls");
            Assert(buttons.All(button => ((SolidColorBrush)button.Foreground).Color == Colors.White), "white window controls");
            Assert(title.Children.Count == 2 && title.Children[1] is TextBlock, "no title bar icon");
            Assert(window.Title == window.Title.ToUpperInvariant(), "uppercase title");
        }
        var controls = DialogControls(window);
        var status = controls.Children.OfType<TextBlock>().Single();
        Assert(status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "estimate for all four masks");
        var options = ((StackPanel)controls.Children[0]).Children.OfType<WrapPanel>().ToArray();
        var preset = options[0].Children.OfType<ComboBox>()
            .FirstOrDefault(combo => combo.SelectedItem.ToString() == "Год (12 полных месяцев)");
        if (preset != null)
        {
            var dates = options[1].Children.OfType<DatePicker>().ToArray();
            var lastMonth = dates[1].SelectedDate.Value;
            Assert(dates[0].SelectedDate.Value == lastMonth.AddDays(1).AddMonths(-12), "year preset");
            preset.SelectedIndex = 0;
            Assert(dates[0].SelectedDate.Value == lastMonth.AddDays(1).AddMonths(-1) && !dates[0].IsEnabled, "previous month preset");
            preset.SelectedIndex = 1;
            dates[0].SelectedDate = new DateTime(2025, 3, 15);
            Assert(dates[0].SelectedDate.Value == new DateTime(2025, 3, 1) &&
                dates[1].SelectedDate.Value == new DateTime(2025, 3, 31), "calendar month picker");
            preset.SelectedIndex = 3;
            Assert(dates.All(date => date.IsEnabled), "custom date range");
        }
        var groupSelector = options[0].Children.OfType<ComboBox>().Single(combo => combo.SelectedItem.ToString() == "Активная: QA");
        groupSelector.SelectedIndex = 1;
        Assert(status.Text.Contains("Запросов к XMLRiver: до 8. Стоимость: до 0,2 ₽"), "all groups remains explicitly selectable");
        groupSelector.SelectedIndex = 0;
        var masks = options
            .SelectMany(row => row.Children.OfType<CheckBox>())
            .Where(mask => new[] { "QUERY", "\"QUERY\"", "\"!QUERY\"" }.Contains((string)mask.Content));
        foreach (var mask in masks)
            mask.IsChecked = false;
        Assert(status.Text.Contains("Запросов к XMLRiver: до 1. Стоимость: до 0,025 ₽"), "estimate for one mask");
        window.Close();
    }

    private static StackPanel DialogControls(SeasonalityWindow window)
    {
        return (StackPanel)((DockPanel)((DockPanel)window.Content).Children[1]).Children[0];
    }

    private static void Assert(bool condition, string description)
    {
        if (!condition)
            throw new Exception("Verification failed: " + description);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private sealed class Stub : IInterceptor
    {
        private readonly string member;
        private readonly Func<object> result;
        public Stub(string member, Func<object> result) { this.member = member; this.result = result; }
        public void Intercept(IInvocation call)
        {
            if (call.Method.Name != member)
                throw new NotSupportedException(call.Method.Name);
            call.ReturnValue = result();
        }
    }
}
