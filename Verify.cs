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
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Castle.DynamicProxy;
using Infragistics.Windows.DataPresenter;
using KeyCollector.Module.SERP.Shared.Models;
using KeyCollector.Module.SERP.Shared.Models.Data;
using KeyCollector.Module.SERP.Shared.Models.Position;
using KeyCollector.Module.SERP.Shared.Parsing;
using KeyCollector.Project;
using KeyCollector.Providers;
using KeyCollector.Providers.Model;
using KeyCollector.Services;
using KeyCollector.SQL;

internal static class Verify
{
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out uint color, int size);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindowEnabled(IntPtr window);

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
        try
        {
            Check(args[1]);
            VerifyNativeSerpCounters(installation);
            Console.WriteLine("OK: native region catalog and mapping, four masks, month/week/day ranges, GET encoding, offline XMLRiver parsing, rejection of API errors, project storage, window palette and initialization.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Environment.ExitCode = 1;
        }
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
        Assert(RegionPicker.DisplayRegionNames("213,2,2147483647") == "Москва, Санкт-Петербург, 2147483647" &&
            RegionPicker.DisplayRegionNames("") == "Все регионы", "use names for saved region IDs");
        VerifySeasonalityChart();
        Throws<ArgumentException>(() => RegionPicker.FormatRegions("Неизвестный регион", null, new RegionPicker.Entry[0]));
        CheckRegionPreferences(work);
        var tops = WordstatData.Parse("{\"associations\":[{\"isAssociations\":true,\"value\":\"10072\",\"text\":\"дядя вова +мы +с +тобой\"}]," +
            "\"popular\":[{\"isAssociations\":false,\"value\":\"20\",\"text\":\"вовочка дюймовочкин\"}]}");
        Assert(WordstatData.Page(tops.Associations, 1)["дядя вова +мы +с +тобой"] == 10072 &&
            WordstatData.Page(tops.Popular, 1)["вовочка дюймовочкин"] == 20, "top lists and plus operators");
        var annual = new SeasonalityPeriod("month", new DateTime(2025, 1, 1), new DateTime(2025, 12, 31));
        Assert(annual.Dates().Count() == 12, "12 months");
        Assert(new SeasonalityPeriod("week", new DateTime(2025, 1, 6), new DateTime(2025, 1, 26)).Dates().Count() == 3, "3 weeks");
        var today = DateTime.UtcNow.AddHours(3).Date;
        Assert(new SeasonalityPeriod("day", today.AddDays(-3), today.AddDays(-1)).Dates().Count() == 3, "3 days");
        Throws<ArgumentException>(() => new SeasonalityPeriod("month", new DateTime(2025, 1, 2), new DateTime(2025, 12, 31)));
        Throws<ArgumentException>(() => new SeasonalityPeriod("week", new DateTime(2025, 1, 7), new DateTime(2025, 1, 26)));
        Throws<ArgumentException>(() => new SeasonalityPeriod("day", today.AddDays(-2), today.AddDays(-1)));
        Throws<ArgumentException>(() => new SeasonalityPeriod("day", today.AddDays(-61), today.AddDays(-59)));
        Assert(SeasonalityMasks.SupportsDynamics("станок +для резки", "month") &&
            !SeasonalityMasks.SupportsDynamics("\"станок +для резки\"", "month") &&
            !SeasonalityMasks.SupportsDynamics("[!станок !резка]", "week") &&
            SeasonalityMasks.SupportsDynamics("[!станок !резка]", "day"), "limit advanced operators to daily history");
        var daily = new SeasonalityPeriod("day", today.AddDays(-3), today.AddDays(-1));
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
        Assert(selectedMonth.FrequencyFor(singleMonth) == 2 && selectedMonth.PreviousMonth == 11,
            "selected month total excludes both padding and preceding-month totalValue");
        string fixtures = Path.Combine(work, "fixtures");
        Directory.CreateDirectory(fixtures);
        File.WriteAllText(Path.Combine(fixtures, XmlRiverClient.FixtureName(ordered, "213,2", "desktop", "history:month:01.01.2025:31.12.2025")), data);
        var client = new XmlRiverClient(new Settings { UpstreamUrl = url, AllowLiveRequests = false, OfflineFixtureDirectory = fixtures });
        SeasonalitySeries actual = client.FetchSeasonality(ordered, "213,2", "desktop", annual, CancellationToken.None);
        Assert(actual.Values.Count == 12 && actual.Values["2025-01-01"] == 0 && actual.Values.Values.Sum() == 66, "monthly response, zero, sum");
        Throws<ProviderException>(() => SeasonalitySeries.Parse("{\"code\":101,\"error\":\"maintenance\"}", annual));
        var gap = SeasonalitySeries.Parse(WordstatData.Json().Serialize(new { totalValue = 11, graph = new { tableData = points.Skip(1).ToArray() } }), annual);
        Assert(actual.FrequencyFor(annual) == 66, "frequency total for twelve months");
        Throws<InvalidDataException>(() => gap.FrequencyFor(annual));
        actual.Values["2025-12-01"] = (long)int.MaxValue + 1;
        Throws<InvalidDataException>(() => actual.FrequencyFor(annual));
        actual.Values["2025-12-01"] = 11;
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
            var frequencies = new XmlRiverFrequencyStore(project);
            frequencies.Initialize();
            VerifyRollingFrequency(open, frequencies, project);
            var lastMonth = XmlRiverFrequencyStore.CurrentMonth().AddMonths(-1);
            for (int slot = 0; slot < 4; slot++)
            {
                if (slot != 3)
                    frequencies.SaveMonth(5, slot, "fixture", "", "", lastMonth, slot == 0 ? 0 : 1);
                frequencies.SaveMonth(9, slot, "fixture", "", "", lastMonth, 2);
            }
            Assert(store.Read().Count == 0, "project without history");
            var marked = store.Keywords();
            var keyword = marked.Single(row => row.GroupId == 1);
            Assert(marked.Count == 2 && keyword.Id == 5, "marked rows only");
            var missing = store.WithMissingFrequencies();
            Assert(missing.Count == 2 && missing.Single(value => value.Id == 5).MissingFrequencyFields == 8 &&
                missing.Single(value => value.Id == 8).MissingFrequencyFields == 15, "missing masks and explicit zero");
            var firstRun = store.BeginRun();
            Assert(store.Save(firstRun, keyword, SeasonalityMasks.Defaults[3], ordered, annual, "213,2", "desktop", actual), "save");
            var saved = new SeasonalityStore(project).Read().Single();
            Assert(saved.Total == 66 && saved.Query == ordered && saved.Coverage == "12/12" &&
                saved.Values["2025-01-01"] == 0 && saved.CollectedAt != "—", "persist full series with the run time");
            Assert(!store.Save(firstRun, keyword, SeasonalityMasks.Defaults[3], ordered, annual, "213,2", "desktop", gap),
                "duplicate within the same run must preserve the initial record");
            var secondRun = store.BeginRun();
            Assert(store.Save(secondRun, keyword, SeasonalityMasks.Defaults[3], ordered, annual, "213,2", "desktop", gap),
                "keep a later, incomplete run with identical scope");
            var history = new SeasonalityStore(project).Read();
            Assert(history.Count == 2 && history.Any(item => item.Total == 66),
                "preserve both runs with the same settings after reopening");
            saved = history.Single(item => !item.Total.HasValue);
            Assert(!saved.Total.HasValue && saved.Coverage == "11/12" && !saved.Values.ContainsKey("2025-01-01"), "no fabricated annual total");
            using (var connection = open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"CREATE TABLE Module_XMLRiverNew_Seasonality AS
SELECT KeywordId,Mask,Query,Grouping,StartDate,EndDate,Regions,Devices,Series,Total,ExpectedCount
FROM Module_XMLRiverNew_SeasonalityHistory WHERE Total IS NOT NULL";
                command.ExecuteNonQuery();
            }
            history = new SeasonalityStore(project).Read();
            Assert(history.Count == 3 && history.Last().CollectedAt == "—" && history.Last().Total == 66,
                "show existing project records alongside the new collection history");
            var otherKeyword = marked.Single(row => row.GroupId == 3);
            Assert(store.Save(secondRun, otherKeyword, SeasonalityMasks.Defaults[3], ordered, annual, "2,213", "desktop", actual),
                "store the second selected phrase");
            history = store.Read(new[] { (int)keyword.Id, (int)otherKeyword.Id });
            Assert(store.Read(new[] { (int)otherKeyword.Id }).Count == 1, "read history for the selected phrase");
            var combined = SavedSeasonality.CombinedLatest(history.OrderBy(item => item.RunId == secondRun.Id ? 0 : 1), 2).Single();
            Assert(!combined.Total.HasValue && combined.Coverage == "11/12" && combined.Values["2025-02-01"] == 2 &&
                !combined.Values.ContainsKey("2025-01-01"), "sum compatible periods and preserve gaps");
            var bothComplete = history.Where(item => item.Total.HasValue && item.RunId != null);
            Assert(SavedSeasonality.CombinedLatest(bothComplete, 2).Single().Total == 132,
                "sum full histories despite a different region order");
            Assert(!SavedSeasonality.CombinedLatest(history, 3).Any(), "avoid partial selection totals");
            var days = daily.Dates().ToArray();
            var oldDays = DailySeries(daily, days[0], 5, days[1], 6);
            int partialTotal;
            Assert(oldDays.TryFrequencyFor(daily, out partialTotal, true) && partialTotal == 11 &&
                !oldDays.TryFrequencyFor(daily, out partialTotal), "opt in to writing a partial daily sum");
            string mask = SeasonalityMasks.Defaults[3];
            var dailyRun = store.BeginRun();
            Assert(store.Save(dailyRun, keyword, mask, ordered, daily, "213", "desktop", oldDays), "save initial partial daily history");
            var newDays = DailySeries(daily, days[0], 0, days[2], 7);
            var completed = store.CompleteFromHistory(keyword, mask, ordered, daily, "213", "desktop", newDays);
            Assert(completed.FrequencyFor(daily) == 13 && completed.Values[SeasonalitySeries.DateKey(days[0])] == 0,
                "fill missing days from history and use the fresh value for duplicate dates");
            Assert(!store.CompleteFromHistory(keyword, mask, ordered, daily, "2", "desktop", newDays)
                .TryFrequencyFor(daily, out partialTotal), "keep archives for different regions separate");
            VerifyEstimate(new SeasonalityWindow(project, null, activeGroupIds: new[] { 1 }, activeGroupName: "QA"));
            var emptyGroup = new SeasonalityWindow(project, null, activeGroupIds: new[] { 4 }, activeGroupName: "Без отметок");
            var emptyControls = DialogControls(emptyGroup);
            Assert(emptyControls.Children.OfType<TextBlock>().Single().Text.Contains("Запросов к XMLRiver: до 0. Стоимость: до 0 ₽"),
                "empty active group does not include other groups");
            emptyGroup.Close();
            VerifySeasonalityResume(project, store, keyword);
            VerifyQuickSerpResume(project, store, work);
            VerifyQuickSerpPositionWrites(keyword);
            VerifyQuickSerpSitePreference(store, project, work);
            VerifyModelessTools(project, store, work);
        }
    }

    private static void VerifyModelessTools(IProjectManager project, SeasonalityStore keywords, string work)
    {
        var owner = new Window { Width = 260, Height = 145, ShowActivated = false };
        var frequencyWindows = new ProjectToolWindows();
        var serpWindows = new ProjectToolWindows();
        var frequency = new SeasonalityWindow(project, null);
        var serp = new QuickSerpWindow(keywords, new QuickSerpJobStore(project), null, null, new[] { 1 }, "QA", null,
            Path.Combine(work, "test-modeless-serp-region.txt"));
        owner.Show();
        try
        {
            frequencyWindows.Show(project, frequency, owner);
            serpWindows.Show(project, serp, owner);
            Assert(frequency.IsVisible && serp.IsVisible && IsWindowEnabled(new WindowInteropHelper(owner).Handle),
                "both collection tools stay open without disabling the main window");
            frequency.WindowState = WindowState.Minimized;
            Assert(frequencyWindows.TryActivate(project) && frequency.WindowState == WindowState.Normal,
                "calling the same tool activates and restores its existing window");
            frequencyWindows.Close(project);
            serpWindows.Close(project);
            Assert(!frequencyWindows.TryActivate(project) && !serpWindows.TryActivate(project),
                "closed project tools are no longer registered");
        }
        finally
        {
            owner.Close();
        }
    }

    private static void VerifyQuickSerpResume(IProjectManager project, SeasonalityStore keywords, string work)
    {
        var jobs = new QuickSerpJobStore(project);
        var rows = keywords.Keywords(false).ToArray();
        var request = new QuickSerpRequest(QuickSerpSource.YandexLive, 30, "213", "ru", "ru", "desktop", "example.ru", true);
        var pending = new PendingQuickSerp(QuickSerpJob.Create(request, rows));
        var written = new List<long>();
        Action<SeasonalityKeyword, QuickSerpResult> write = (row, result) =>
        {
            Assert(result.Items.Count == 3 && result.DocsCount == 75L, "rebuild the full result including the cached page");
            written.Add(row.Id);
        };
        Func<QuickSerpRequest, string, int, CancellationToken, QuickSerpPage> fetch = (query, phrase, page, token) =>
            new QuickSerpPage(new[] { new QuickSerpItem(page * 10 + 1, new Uri("https://another.example/"), "Title", "Snippet") }, 10, 75);
        jobs.Start(pending, null);
        using (var cancellation = new CancellationTokenSource())
            Throws<OperationCanceledException>(() => QuickSerpJobRunner.Collect(jobs, pending, keywords.IsCurrentKeyword, write, fetch,
                saved => cancellation.Cancel(), cancellation.Token));
        Assert(written.SequenceEqual(rows.Take(2).Select(row => row.Id)) && jobs.Pending().Next == 2,
            "persist the two finished phrases after a controlled stop");

        pending = jobs.Pending();
        Assert(pending.Job.Region == "213" && pending.Job.TargetHost == "example.ru" &&
            pending.Job.Source == QuickSerpSource.YandexLive, "preserve the source, domain, and region on reopening");
        Throws<ProviderException>(() => QuickSerpJobRunner.Collect(jobs, pending, keywords.IsCurrentKeyword, write,
            (query, phrase, page, token) =>
            {
                if (page == 1)
                    throw new ProviderException(500);
                return fetch(query, phrase, page, token);
            }, saved => { }, CancellationToken.None));
        Assert(jobs.Pending().Next == 2 && jobs.CachedPageCount(pending.Job.Id) == 1,
            "keep the first page when a later page returns error 500");

        jobs.SaveTiming(QuickSerpSource.YandexXml, 1.1m);
        jobs.SaveTiming(QuickSerpSource.YandexLive, 3.8m);
        var reopened = new QuickSerpJobStore(project);
        var timings = reopened.ReadTimings();
        Assert(timings[QuickSerpSource.YandexXml] == 1.1m && timings[QuickSerpSource.YandexLive] == 3.8m,
            "track actual XML and live search speeds separately");
        var window = new QuickSerpWindow(keywords, reopened, null, null, new[] { 1 }, "QA", null,
            Path.Combine(work, "test-quick-serp-region.txt"));
        var body = (StackPanel)DialogFrame(window).Children[1];
        Assert(body.Children.OfType<TextBlock>().First().Text.Contains("До 2 запросов. Примерно 8 сек") &&
            body.Children.OfType<StackPanel>().Last().Children.OfType<Button>()
                .Single(button => Equals(button.Content, "Продолжить")).Visibility == Visibility.Visible,
            "offer to resume and estimate only the remaining possible pages");
        window.Close();

        var sent = new List<int>();
        QuickSerpJobRunner.Collect(reopened, reopened.Pending(), keywords.IsCurrentKeyword, write,
            (query, phrase, page, token) =>
            {
                sent.Add(page);
                return fetch(query, phrase, page, token);
            }, saved => { }, CancellationToken.None);
        Assert(sent.SequenceEqual(new[] { 1, 2 }) && written.SequenceEqual(rows.Select(row => row.Id)) &&
            reopened.Pending() == null, "finish the same job without resending the cached page or rewriting complete phrases");
    }

    private static void VerifyQuickSerpPositionWrites(SeasonalityKeyword keyword)
    {
        var sent = new List<int>();
        var request = new QuickSerpRequest(QuickSerpSource.YandexLive, 30, "213", "ru", "ru", "desktop", "example.ru", false);
        var result = QuickSerpResult.Collect(request, keyword.Phrase, (query, phrase, page, token) =>
        {
            sent.Add(page);
            var url = page == 0 ? "https://other.example/" : "https://example.ru/page";
            var item = new QuickSerpItem(page * 10 + 1, new Uri(url), "Title", "Snippet");
            return new QuickSerpPage(new[] { item }, 10, 123);
        }, CancellationToken.None);
        Assert(sent.SequenceEqual(new[] { 0, 1 }), "position lookup stops after finding the target page");

        var positions = new List<SERPPositionInfo>();
        var entries = new List<SERPDataInfo>();
        var generator = new ProxyGenerator();
        var manager = generator.CreateInterfaceProxyWithoutTarget<ISERPParsingProjectManager>(new Stub(call =>
        {
            switch (call.Method.Name)
            {
                case "GetLastSERPPosition": call.ReturnValue = 15; break;
                case "WriteSERPPositionToProject": positions.Add((SERPPositionInfo)call.Arguments[0]); break;
                case "WriteSERPDataToProject": entries.Add((SERPDataInfo)call.Arguments[0]); break;
                default: throw new NotSupportedException(call.Method.Name);
            }
        }));
        var factory = generator.CreateInterfaceProxyWithoutTarget<ISERPParsingProjectManagerFactory>(new Stub("Create", () => manager));
        var engine = (ISearchEngineInfo)generator.CreateInterfaceProxyWithoutTarget(typeof(ISERPDataSupportedSearchEngineInfo),
            new[] { typeof(ISERPPositionSupportedSearchEngineInfo) });
        int calculations = 0;
        var project = new QuickSerpProject(null, null, factory, engine, () => (data, phrase) =>
        {
            calculations++;
            Assert(phrase == keyword.Phrase, "pass the original project phrase to the SERP calculator");
            return new SERPCalculatedData(data.DocsCount.Value, 1, 0, data.Results);
        });

        project.Writer(null, true, false)(keyword, result);
        Assert(positions.Count == 1 && entries.Count == 0 && calculations == 0, "positions only when secondary SERP data is disabled");
        var writeWithSerp = project.Writer(null, true, true);
        writeWithSerp(keyword, result);
        Assert(positions.Count == 2 && positions.Last().Position == 11 && positions.Last().PreviousPosition == 15 &&
            positions.Last().URL == "https://example.ru/page", "persist the position and the matched URL");
        var entry = entries.Single();
        Assert(entry.SecondaryData && entry.CalculatedData.MainPagesCount == 1 && entry.CalculatedData.TitlesWithKeywordFoundCount == 0 &&
            entry.TaskKeywordItem.KeywordId == keyword.Id &&
            entry.Data.DocsCount == 123 && entry.Data.Results.Select(item => item.Index).SequenceEqual(new[] { 1, 11 }),
            "write already fetched pages with both calculated counters as native secondary data");

        result.Match = null;
        writeWithSerp(keyword, result);
        Assert(!positions.Last().Position.HasValue && entries.Count == 2, "save fetched SERP pages even if the target is missing");
        writeWithSerp(keyword, new QuickSerpResult());
        Assert(positions.Count == 4 && entries.Count == 2, "skip writing an empty secondary SERP");
        project.Writer(null, false, false)(keyword, result);
        Assert(positions.Count == 4 && entries.Count == 3 && !entries.Last().SecondaryData && entries.Last().CalculatedData != null,
            "write explicit top collection with calculated counters as primary data");
    }

    private static void VerifyNativeSerpCounters(string installation)
    {
        var native = Assembly.LoadFrom(Path.Combine(installation, "Modules", "Modules", "Module.SERP.dll"));
        var settings = new SERPDataCounterCalculationSettingsData { IgnoreWordsForm = false, Range = 10 };
        var generator = new ProxyGenerator();
        var preferences = generator.CreateInterfaceProxyWithoutTarget<ISERPDataSettings>(new Stub("get_CalculationSettings", () => settings));
        var keywordProcessor = generator.CreateInterfaceProxyWithoutTarget<IKeywordProcessor>(new Stub(call =>
        {
            switch (call.Method.Name)
            {
                case "KeywordContains":
                    call.ReturnValue = ((string)call.Arguments[0]).IndexOf("станок", StringComparison.OrdinalIgnoreCase) >= 0;
                    break;
                case "GetFilteredKeyword_NoCache": call.ReturnValue = call.Arguments[0]; break;
                default: throw new NotSupportedException(call.Method.Name);
            }
        }));
        var factory = generator.CreateInterfaceProxyWithoutTarget<IKeywordProcessorFactory>(new Stub("Create", () => keywordProcessor));
        var type = native.GetType("KeyCollector.Module.SERP.Services.Data.SERPDataCalculationService", true);
        var calculator = Activator.CreateInstance(type, preferences, factory);
        var items = new[] { new SERPResultItem("https://example.ru/", "Купить станок", "Description", 1) }
            .Concat(Enumerable.Range(2, 9).Select(index => new SERPResultItem("https://other.ru/catalog/" + index, "Каталог", "Description", index)))
            .Concat(new[] { new SERPResultItem("https://third.ru/", "Станок", "Description", 11) }).ToArray();
        var data = new SERPData(123);
        data.SetPageItemsBorder(1, 11);
        data.AddResults(items);
        var calculate = type.GetMethod("CalculateSERPData");
        var primary = (SERPCalculatedData)calculate.Invoke(calculator, new object[] { data, "станок", false });
        Assert(primary.MainPagesCount == 2 && primary.TitlesWithKeywordFoundCount == 2 && primary.Results.Count() == 11,
            "the real Key Collector calculator returns counts and full SERP");
        var shortResult = new SERPData(123);
        shortResult.SetPageItemsBorder(1, 3);
        shortResult.AddResults(items.Take(3));
        var secondary = (SERPCalculatedData)calculate.Invoke(calculator, new object[] { shortResult, "станок", true });
        var calculated = (SERPCalculatedData)calculate.Invoke(calculator, new object[] { shortResult, "станок", false });
        Assert(!secondary.MainPagesCount.HasValue && !secondary.TitlesWithKeywordFoundCount.HasValue,
            "native secondary calculation can leave both counters blank on a partially fetched SERP");
        Assert(calculated.MainPagesCount == 1 && calculated.TitlesWithKeywordFoundCount == 1,
            "calculate both counters for the available results before saving secondary SERP data");
    }

    private static void VerifyQuickSerpSitePreference(SeasonalityStore keywords, IProjectManager project, string work)
    {
        string path = Path.Combine(work, "verify-site-" + Guid.NewGuid().ToString("N") + ".txt");
        var jobs = new QuickSerpJobStore(project);
        Func<QuickSerpWindow> open = () => new QuickSerpWindow(keywords, jobs, null, null, new[] { 1 }, "QA", null,
            Path.Combine(work, "test-quick-serp-region.txt"), sitePreferences: path);
        Func<QuickSerpWindow, TextBox> site = window =>
        {
            var body = (StackPanel)DialogFrame(window).Children[1];
            var options = body.Children.OfType<StackPanel>().First();
            return options.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<StackPanel>())
                .SelectMany(row => row.Children.OfType<TextBox>()).Single(text => AutomationProperties.GetName(text) == "Домен сайта");
        };
        try
        {
            var first = open();
            site(first).Text = "https://example.ru/catalog/";
            first.Close();
            Assert(File.ReadAllText(path) == "example.ru", "remember the site hostname on close");
            var reopened = open();
            Assert(site(reopened).Text == "example.ru", "restore the site domain on reopening");
            site(reopened).Text = "invalid host";
            reopened.Close();
            Assert(File.ReadAllText(path) == "example.ru", "keep the last valid domain after an invalid edit");
            var cleared = open();
            site(cleared).Clear();
            cleared.Close();
            Assert(File.ReadAllText(path) == "", "remember that the domain was cleared");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void VerifySeasonalityResume(IProjectManager project, SeasonalityStore store, SeasonalityKeyword keyword)
    {
        var today = DateTime.UtcNow.AddHours(3).Date;
        var period = new SeasonalityPeriod("day", today.AddDays(-40), today.AddDays(-38));
        var run = new SeasonalityRun();
        var job = new SeasonalityJob
        {
            RunId = run.Id, StartedAt = run.StartedAt,
            Grouping = period.Grouping, Start = SeasonalitySeries.DateKey(period.Start), End = SeasonalitySeries.DateKey(period.End),
            Regions = "213", Devices = "desktop", UpdateTable = true,
            Rows = new[] { keyword }, Masks = SeasonalityMasks.Defaults.ToArray()
        };
        var pending = new PendingSeasonality(job, new SeasonalityProgress());
        var series = new SeasonalitySeries(period.Dates().ToDictionary(SeasonalitySeries.DateKey, date => 5L), 0);
        store.StartJob(pending, null);
        var sent = new List<string>();
        var firstWindow = new SeasonalityWindow(project, null);
        using (var cancellation = new CancellationTokenSource())
        {
            Throws<OperationCanceledException>(() => firstWindow.Collect(pending, false, new Progress<string>(),
                null, cancellation.Token, (query, requestPeriod, token) =>
                {
                    sent.Add(query);
                    cancellation.Cancel();
                    return series;
                }));
        }
        firstWindow.Close();
        Assert(sent.SequenceEqual(new[] { keyword.Phrase }), "stop after the first response without sending a second request");
        var reopenedStore = new SeasonalityStore(project);
        var reopened = reopenedStore.Pending();
        Assert(reopened.Progress.Next == 1 && reopened.Progress.UpdatedFields == 1 &&
            reopened.Job.RunId == run.Id && reopened.Job.Start == job.Start && reopened.Job.Regions == "213",
            "reopen the same pending job and its checkpoint");

        var quote = SeasonalityMasks.Defaults[1];
        Assert(store.Save(run, keyword, quote, SeasonalityMasks.Build(keyword.Phrase, quote), period, "213", "desktop", series),
            "simulate a response stored before its checkpoint was committed");
        var secondWindow = new SeasonalityWindow(project, null);
        var resume = DialogControls(secondWindow).Children.OfType<WrapPanel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(button => Equals(button.Content, "Продолжить"));
        Assert(resume.IsEnabled && resume.Visibility == Visibility.Visible, "offer to resume when the window opens again");
        string resumeStatus = DialogControls(secondWindow).Children.OfType<TextBlock>().Single().Text;
        Assert(resumeStatus.Contains("Проверено масок 1 из 4.") && resumeStatus.Contains("До завершения примерно 4 сек"),
            "show cumulative progress and estimate remaining time from the three pending masks");
        string summary = secondWindow.Collect(reopened, true, new Progress<string>(), null, CancellationToken.None,
            (query, requestPeriod, token) =>
            {
                sent.Add(query);
                return series;
            });
        secondWindow.Close();
        Assert(sent.Skip(1).SequenceEqual(SeasonalityMasks.Defaults.Skip(2).Select(mask => SeasonalityMasks.Build(keyword.Phrase, mask))) &&
            sent.Count == 3, "resume sends only the masks with no stored response");
        Assert(summary.Contains("Проверено масок 4 из 4.") && summary.Contains("Обновлено ячеек частот: 4") &&
            reopenedStore.Pending() == null && reopenedStore.Read().Count(item => item.RunId == run.Id) == 4,
            "preserve one run and all four results, then clear the finished checkpoint");

        var full = new SeasonalityPeriod("day", today.AddDays(-60), today.AddDays(-1));
        var nextDay = full.AvailableForRequest(today.AddDays(1));
        Assert(nextDay.Start == full.Start.AddDays(1) && nextDay.End == full.End &&
            full.AvailableForRequest(today.AddDays(60)) == null, "continue only the dates still allowed by Wordstat");
    }

    private static void VerifyRollingFrequency(Func<DbConnectionProxy> open, XmlRiverFrequencyStore frequencies,
        IProjectManager project)
    {
        const string query = "точная тестовая фраза";
        const long id = 8;
        frequencies.SaveMonth(id, 2, query, "213", "desktop", new DateTime(2026, 1, 1), 10);
        frequencies.SaveMonth(id, 2, query, "213", "desktop", new DateTime(2026, 12, 1), 20);
        frequencies.SaveDays(id, new[] { 2 }, query, "213", "desktop",
            new Dictionary<string, long> { { "2027-01-01", 1 }, { "2027-01-02", 4 } });
        frequencies.SaveDays(id, new[] { 2 }, query, "213", "desktop",
            new Dictionary<string, long> { { "2027-01-01", 2 }, { "2027-01-03", 2 } });
        var previousMonth = XmlRiverFrequencyStore.CurrentMonth().AddMonths(-1);
        frequencies.SaveMonth(9, 3, query, "213", "desktop", previousMonth, 37);
        VerifyFrequencyGrid(project, frequencies, previousMonth);
        using (var connection = open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT XRMonthMask,XRYearMask,XRYearMaskDays FROM " +
                XmlRiverFrequencyStore.Table + " WHERE KeywordId=9";
            using (var reader = command.ExecuteReader())
                Assert(reader.Read() && reader.GetInt64(0) == 38 && reader.GetInt64(1) == 38 &&
                    reader.GetInt64(2) == DateTime.DaysInMonth(previousMonth.Year, previousMonth.Month),
                    "the native grid table contains the stored month, year and coverage for the custom mask");
            command.CommandText = "SELECT XRMonthExact,XRYearExact,XRYearExactDays FROM (" +
                XmlRiverFrequencyStore.Projection("'2027-01-01'") + ") WHERE KeywordId=8";
            using (var reader = command.ExecuteReader())
                Assert(reader.Read() && reader.GetInt64(0) == 20 && reader.GetInt64(1) == 30 && reader.GetInt64(2) == 62,
                    "December frequency and yearly projection before January closes");
            command.CommandText = "SELECT XRMonthExact,XRYearExact,XRYearExactDays FROM (" +
                XmlRiverFrequencyStore.Projection("'2027-02-01'") + ") WHERE KeywordId=8";
            using (var reader = command.ExecuteReader())
            {
                Assert(reader.Read() && reader.GetInt64(0) == 8 && reader.GetInt64(1) == 28 && reader.GetInt64(2) == 34,
                    "new January replaces old January and duplicate day values are updated");
                var generator = new ProxyGenerator();
                var row = new KeywordItem(generator.CreateInterfaceProxyWithoutTarget<IKeywordsManager>(),
                    generator.CreateInterfaceProxyWithoutTarget<IRowColorProvider>(),
                    generator.CreateInterfaceProxyWithoutTarget<ICellColorProvider>(), 16, 8, 1, 0, DateTime.Today);
                var provider = new XmlRiverFrequencyColumns("Verify", 3);
                var indexes = Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName);
                Assert(provider.PrepareReading(indexes), "recognize XMLRiver columns in the grid query");
                provider.FillModuleSpecificKeywordData(reader, indexes, row);
                var cell = new TextBlock();
                cell.SetBinding(TextBlock.TextProperty, new Binding("[3].XRYearExact") { Source = row });
                Assert(cell.Text == "28", "display the persisted year frequency through the native keyword item");
                var previous = new KeyCollector.Models.FieldLabel("XMLRiver Своя маска · месяц",
                    "XMLRiver Своя маска · месяц");
                var current = new KeyCollector.Models.FieldLabel("[\"!\"] · месяц",
                    "[\"!\"] · месяц", "Frequency", "file:///frequency.png");
                Assert(XmlRiverFrequencyColumns.UpdateLabel(previous, current, "XRMonthMask") &&
                    previous.Header == current.Header && previous.FullHeader == current.FullHeader &&
                    previous.IconPath == current.IconPath, "migrate a saved XMLRiver label and icon");
                previous.Header = "XMLRiver [\"!\"] · месяц";
                Assert(XmlRiverFrequencyColumns.UpdateLabel(previous, current, "XRMonthMask") &&
                    previous.Header == current.Header, "remove the XMLRiver prefix from the previous default label");
                previous.Header = "Мой заголовок";
                Assert(!XmlRiverFrequencyColumns.UpdateLabel(previous, current, "XRMonthMask") &&
                    previous.Header == "Мой заголовок", "preserve a user-edited header");
            }
        }
    }

    private static void VerifyFrequencyGrid(IProjectManager project, XmlRiverFrequencyStore frequencies, DateTime month)
    {
        var generator = new ProxyGenerator();
        var keyword = new KeywordItem(generator.CreateInterfaceProxyWithoutTarget<IKeywordsManager>(
            new Stub("get_ProjectManager", () => project)), generator.CreateInterfaceProxyWithoutTarget<IRowColorProvider>(),
            generator.CreateInterfaceProxyWithoutTarget<ICellColorProvider>(), 26, 9, 1, 0, DateTime.Today);
        var values = new FrequencyGridValues(new[] { "XRMonthMask" });
        var table = new XamDataGrid();
        table.FieldLayoutSettings.AutoGenerateFields = false;
        var layout = new FieldLayout();
        var field = new Field
        {
            Name = "XRMonthMask",
            DataType = typeof(long?),
            BindingType = BindingType.UseAlternateBinding,
            AlternateBinding = values.Bind(0)
        };
        layout.Fields.Add(field);
        table.FieldLayouts.Add(layout);
        table.DataSource = new[] { keyword };
        var window = new Window { Width = 260, Height = 145, ShowActivated = false, Content = table };
        window.Show();
        try
        {
            values.SetProject(project);
            VerifyGridCell(table, keyword, "XRMonthMask", 37L);
            frequencies.SaveMonth(9, 3, "точная тестовая фраза", "213", "desktop", month, 38);
            VerifyGridCell(table, keyword, "XRMonthMask", 38L);
        }
        finally
        {
            window.Close();
        }
    }

    private static void VerifyGridCell(XamDataGrid table, KeywordItem keyword, string column, long expected)
    {
        var frame = new DispatcherFrame();
        var timeout = DateTime.UtcNow.AddSeconds(4);
        object observed = null;
        var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        check.Tick += (sender, args) =>
        {
            var record = table.GetRecordFromDataItem(keyword, false);
            observed = record == null ? null : record.Cells[column].Value;
            if (Equals(observed, expected) || DateTime.UtcNow >= timeout)
                frame.Continue = false;
        };
        check.Start();
        Dispatcher.PushFrame(frame);
        check.Stop();
        Assert(Equals(observed, expected), "actual XamDataGrid cell should display stored frequency " + expected);
    }

    private static SeasonalitySeries DailySeries(SeasonalityPeriod period, DateTime first, int firstCount, DateTime second, int secondCount)
    {
        var dates = new[] { first, second };
        var counts = new[] { firstCount, secondCount };
        var points = dates.Select((date, index) => new
        {
            startTimestamp = (long)(date.AddHours(-3) - new DateTime(1970, 1, 1)).TotalMilliseconds,
            absoluteValue = counts[index]
        });
        return SeasonalitySeries.Parse(WordstatData.Json().Serialize(new { totalValue = 11, graph = new { tableData = points } }), period);
    }

    private static void VerifySeasonalityChart()
    {
        Assert(SeasonalityChart.FormatDate("2026-01-01", "month") == "январь 2026" &&
            SeasonalityChart.FormatDate("2026-01-09", "day") == "09.01.2026", "use month names for monthly chart axes");
        var details = new SeasonalityDetails();
        Grid panes = details.WithResults(new DataGrid());
        var splitter = panes.Children.OfType<GridSplitter>().Single();
        var size = new Size(800, 360);
        panes.Measure(size);
        panes.Arrange(new Rect(size));
        double before = panes.ColumnDefinitions[2].ActualWidth;
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(-140, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(-140, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        panes.Measure(size);
        panes.Arrange(new Rect(size));
        Assert(panes.ColumnDefinitions[2].ActualWidth > before, "drag left to widen the graph");
        Assert(details.Items.OfType<TabItem>().Select(item => item.Header).SequenceEqual(new[] { "График", "Столбцы", "Таблица" }),
            "offer line, column and table views");

        if (SystemParameters.HighContrast)
            return;
        var points = new[]
        {
            new SeasonalityPoint { Date = "2025-01-01", Count = 2 },
            new SeasonalityPoint { Date = "2025-02-01" },
            new SeasonalityPoint { Date = "2025-03-01", Count = 4 }
        };
        int[] lineXs = ChartColoredPixels(new SeasonalityChart(), points);
        Assert(lineXs.Any(x => x < 60) && lineXs.Any(x => x > 270) &&
            !lineXs.Any(x => x > 100 && x < 220), "draw data points without connecting them across missing data");
        int[] bars = ChartColoredPixels(new SeasonalityChart(true), points);
        Assert(bars.Any(x => x < 100) && bars.Any(x => x > 235) &&
            !bars.Any(x => x > 155 && x < 190), "draw bars on either side of a missing period");
    }

    private static int[] ChartColoredPixels(SeasonalityChart chart, SeasonalityPoint[] points)
    {
        chart.ShowPoints(points);
        const int width = 320, height = 150;
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return Enumerable.Range(0, width * height)
            .Where(i => pixels[i * 4] == 167 && pixels[i * 4 + 1] == 96 && pixels[i * 4 + 2] == 57)
            .Select(i => i % width).ToArray();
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
            var title = (WordstatTitleBar)DialogFrame(window).Children[0];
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
        Assert(window.Title == "СБОР ЧАСТОТ XMLRIVER", "title of the unified frequency window");
        Assert(status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "estimate all four masks in the default period");
        Assert(status.Text.Contains("Примерное время — 6 сек") &&
            CollectionTime.Estimate(250) == "5 мин 30 сек" &&
            CollectionTime.Estimate(3000) == "1 ч 6 мин 0 сек", "format time using the measured request rate");
        var options = ((StackPanel)controls.Children[0]).Children.OfType<WrapPanel>().ToArray();
        var mode = options[0].Children.OfType<ComboBox>().Single(combo => combo.Items.Contains("Все фразы"));
        Assert(Equals(mode.SelectedItem, "Только отмеченные фразы"), "default to marked phrases in seasonality");
        mode.SelectedIndex = 1;
        Assert(status.Text.Contains("Фраз к обработке: 2"), "collect all unlocked phrases of the active group when chosen");
        mode.SelectedIndex = 0;
        Assert(status.Text.Contains("Фраз к обработке: 1"), "restore marked-only scope");
        var updateTable = options.SelectMany(row => row.Children.OfType<CheckBox>())
            .Single(box => Equals(box.Content, "Обновлять частоты в таблице фраз"));
        Assert(updateTable.IsChecked == false, "updating phrase columns requires opting in");
        string estimate = status.Text;
        updateTable.IsChecked = true;
        Assert(status.Text == estimate, "combined collection uses the same requests");
        var preset = options.SelectMany(row => row.Children.OfType<ComboBox>())
            .Single(combo => combo.Items.Contains("Свой период"));
        var dates = options[1].Children.OfType<DatePicker>().ToArray();
        var grouping = options[1].Children.OfType<ComboBox>().Single(combo => combo.Items.Contains("Дни"));
        var today = DateTime.UtcNow.AddHours(3).Date;
        Assert(Equals(preset.SelectedItem, "Последние 60 дней") && Equals(grouping.SelectedItem, "Дни") &&
            dates[0].SelectedDate.Value == today.AddDays(-60) && dates[1].SelectedDate.Value == today.AddDays(-1),
            "default to the latest 60 complete days");
        preset.SelectedIndex = 2;
        var lastMonth = dates[1].SelectedDate.Value;
        Assert(dates[0].SelectedDate.Value == lastMonth.AddDays(1).AddMonths(-12), "year preset");
        var exact = options.SelectMany(row => row.Children.OfType<CheckBox>())
            .Where(item => new[] { "\"QUERY\"", "\"!QUERY\"", "Своя маска" }.Contains((string)item.Content)).ToArray();
        Assert(exact.Length == 3 && exact.All(item => !item.IsEnabled && item.IsChecked == false),
            "show unavailable masks as unchecked for the year");
        preset.SelectedIndex = 0;
        Assert(dates[0].SelectedDate.Value == lastMonth.AddDays(1).AddMonths(-1) && !dates[0].IsEnabled, "previous month preset");
        Assert(exact.All(item => item.IsEnabled && item.IsChecked == true) &&
            status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "previous month totals support all four masks");
        preset.SelectedIndex = 1;
        dates[0].SelectedDate = new DateTime(2025, 3, 15);
        Assert(dates[0].SelectedDate.Value == new DateTime(2025, 3, 1) &&
            dates[1].SelectedDate.Value == new DateTime(2025, 3, 31), "calendar month picker");
        Assert(exact.All(item => !item.IsEnabled && item.IsChecked == false), "show unavailable masks as unchecked for the chosen month");
        preset.SelectedIndex = preset.Items.IndexOf("Последние 60 дней");
        Assert(grouping.SelectedItem.ToString() == "Дни" && dates[0].SelectedDate.Value == today.AddDays(-60) &&
            dates[1].SelectedDate.Value == today.AddDays(-1), "preset for the latest 60 complete days");
        Assert(status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "one history request per mask across 60 days");
        exact[0].IsChecked = false;
        preset.SelectedIndex = 2;
        preset.SelectedIndex = preset.Items.IndexOf("Последние 60 дней");
        Assert(exact[0].IsChecked == false && exact.Skip(1).All(item => item.IsChecked == true && item.IsEnabled),
            "restore manual mask choices when the chosen detail supports them");
        exact[0].IsChecked = true;
        preset.SelectedIndex = 3;
        Assert(dates.All(date => date.IsEnabled), "custom date range");
        grouping.SelectedIndex = 2;
        Assert(status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "enable all four masks for daily history");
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
        return (StackPanel)((DockPanel)DialogFrame(window).Children[1]).Children[0];
    }

    private static DockPanel DialogFrame(Window window)
    {
        var frame = (Border)window.Content;
        Assert(frame.BorderThickness == new Thickness(1), "one-pixel window border");
        if (!SystemParameters.HighContrast)
            Assert(((SolidColorBrush)frame.BorderBrush).Color == Color.FromRgb(221, 221, 221), "light-gray window border");
        return (DockPanel)frame.Child;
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
        private readonly Action<IInvocation> invoke;
        public Stub(Action<IInvocation> invoke) { this.invoke = invoke; }
        public Stub(string member, Func<object> result) : this(call =>
        {
            if (call.Method.Name != member)
                throw new NotSupportedException(call.Method.Name);
            call.ReturnValue = result();
        }) { }
        public void Intercept(IInvocation call) { invoke(call); }
    }
}
