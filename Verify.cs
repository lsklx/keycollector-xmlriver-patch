using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Web;
using System.Windows.Controls;
using Castle.DynamicProxy;
using KeyCollector.Project;
using KeyCollector.SQL;

internal static class Verify
{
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
        Console.WriteLine("OK: native region catalog and mapping, four masks, month/week/day ranges, GET encoding, offline XMLRiver parsing, rejection of API errors, project storage and window initialization.");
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
        Uri request = XmlRiverClient.BuildSeasonalityUri(url, ordered + " &", "213,2", "desktop", annual);
        var query = HttpUtility.ParseQueryString(request.Query);
        Assert(query["query"] == ordered + " &" && query["pagetype"] == "history" && query["period"] == "month", "GET structure");
        Assert(query["start"] == "01.01.2025" && query["end"] == "31.12.2025" && query["regions"] == "213,2" &&
            query["device"] == "desktop" && request.AbsoluteUri.Contains("%26"), "GET date, scope and encoding");

        var points = annual.Dates().Select((date, index) => new
        {
            startTimestamp = (long)(date.AddHours(-3) - new DateTime(1970, 1, 1)).TotalMilliseconds,
            absoluteValue = index.ToString()
        }).ToArray();
        string data = WordstatData.Json().Serialize(new { totalValue = 11, graph = new { isQueryInvalid = false, tableData = points } });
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
            var emptyControls = (StackPanel)((DockPanel)emptyGroup.Content).Children[0];
            Assert(emptyControls.Children.OfType<TextBlock>().Single().Text.Contains("Запросов к XMLRiver: до 0. Стоимость: до 0 ₽"),
                "empty active group does not include other groups");
            emptyGroup.Close();
        }
    }

    private static void VerifyEstimate(SeasonalityWindow window)
    {
        var controls = (StackPanel)((DockPanel)window.Content).Children[0];
        var status = controls.Children.OfType<TextBlock>().Single();
        Assert(status.Text.Contains("Запросов к XMLRiver: до 4. Стоимость: до 0,1 ₽"), "estimate for all four masks");
        var options = ((StackPanel)controls.Children[0]).Children.OfType<WrapPanel>().ToArray();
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
