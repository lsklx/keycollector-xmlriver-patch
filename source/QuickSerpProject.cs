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
    private readonly IProjectManager project;
    private readonly IParsingProjectManagerFactory parsingFactory;
    private readonly ISERPParsingProjectManagerFactory serpFactory;
    private readonly ISearchEngineInfo engine;

    internal QuickSerpProject(IProjectManager project, IParsingProjectManagerFactory parsingFactory,
        ISERPParsingProjectManagerFactory serpFactory, ISearchEngineInfo engine)
    {
        this.project = project;
        this.parsingFactory = parsingFactory;
        this.serpFactory = serpFactory;
        this.engine = engine;
    }

    internal IParsingProjectManager Open()
    {
        return parsingFactory.Create(project);
    }

    internal Action<SeasonalityKeyword, QuickSerpResult> Writer(IParsingProjectManager parsing, bool positions)
    {
        var manager = serpFactory.Create(parsing);
        if (positions)
        {
            var supported = (ISERPPositionSupportedSearchEngineInfo)engine;
            return (row, result) =>
            {
                var previous = manager.GetLastSERPPosition(row.Id, supported);
                var match = result.Match;
                manager.WriteSERPPositionToProject(new SERPPositionInfo(Keyword(row),
                    match == null ? (int?)null : match.Position, previous,
                    match == null ? null : match.Url.AbsoluteUri), supported);
            };
        }

        var dataEngine = (ISERPDataSupportedSearchEngineInfo)engine;
        return (row, result) =>
        {
            var items = result.Items.Select(item =>
                new SERPResultItem(item.Url.AbsoluteUri, item.Title, item.Snippet, item.Position)).ToArray();
            var data = new SERPData(result.DocsCount.GetValueOrDefault());
            if (items.Length > 0)
                data.SetPageItemsBorder(items[0].Index, items[items.Length - 1].Index);
            data.AddResults(items);
            var calculated = new SERPCalculatedData(result.DocsCount.GetValueOrDefault(), null, null, items);
            manager.WriteSERPDataToProject(new SERPDataInfo(Keyword(row), data, false) { CalculatedData = calculated }, dataEngine);
        };
    }

    private static DbTaskKeyword Keyword(SeasonalityKeyword row)
    {
        return new DbTaskKeyword(0, false, row.Id, row.Phrase, checked((int)row.GroupId));
    }
}
