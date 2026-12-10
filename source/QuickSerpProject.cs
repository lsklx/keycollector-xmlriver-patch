using System;
using System.Linq;
using KeyCollector.Module.SERP.Shared.Models;
using KeyCollector.Module.SERP.Shared.Models.Data;
using KeyCollector.Module.SERP.Shared.Models.Position;
using KeyCollector.Module.SERP.Shared.Parsing;
using KeyCollector.Parsing;
using KeyCollector.Project;
using KeyCollector.Project.Models;

internal sealed class QuickSerpProject
{
    internal delegate SERPCalculatedData CalculateMetrics(SERPData data, string phrase);

    private readonly IProjectManager project;
    private readonly IParsingProjectManagerFactory parsingFactory;
    private readonly ISERPParsingProjectManagerFactory serpFactory;
    private readonly ISearchEngineInfo engine;
    private readonly Func<CalculateMetrics> createCalculator;

    internal QuickSerpProject(IProjectManager project, IParsingProjectManagerFactory parsingFactory,
        ISERPParsingProjectManagerFactory serpFactory, ISearchEngineInfo engine, Func<CalculateMetrics> createCalculator)
    {
        this.project = project;
        this.parsingFactory = parsingFactory;
        this.serpFactory = serpFactory;
        this.engine = engine;
        this.createCalculator = createCalculator;
    }

    internal IParsingProjectManager Open()
    {
        return parsingFactory.Create(project);
    }

    internal Action<SeasonalityKeyword, QuickSerpResult> Writer(IParsingProjectManager parsing, bool positions, bool secondaryData)
    {
        var manager = serpFactory.Create(parsing);
        var calculate = !positions || secondaryData ? createCalculator() : null;
        return (row, result) =>
        {
            var keyword = Keyword(row);
            if (positions)
            {
                var supported = (ISERPPositionSupportedSearchEngineInfo)engine;
                var previous = manager.GetLastSERPPosition(row.Id, supported);
                var match = result.Match;
                manager.WriteSERPPositionToProject(new SERPPositionInfo(keyword,
                    match == null ? (int?)null : match.Position, previous,
                    match == null ? null : match.Url.AbsoluteUri), supported);
                if (calculate == null || result.Items.Count == 0)
                    return;
            }

            var items = result.Items.Select(item =>
                new SERPResultItem(item.Url.AbsoluteUri, item.Title, item.Snippet, item.Position)).ToArray();
            var data = new SERPData(result.DocsCount.GetValueOrDefault());
            if (items.Length > 0)
                data.SetPageItemsBorder(items[0].Index, items[items.Length - 1].Index);
            data.AddResults(items);
            var entry = new SERPDataInfo(keyword, data, positions) { CalculatedData = calculate(data, row.Phrase) };
            manager.WriteSERPDataToProject(entry, (ISERPDataSupportedSearchEngineInfo)engine);
        };
    }

    private static DbTaskKeyword Keyword(SeasonalityKeyword row)
    {
        return new DbTaskKeyword(0, false, row.Id, row.Phrase, checked((int)row.GroupId));
    }
}
