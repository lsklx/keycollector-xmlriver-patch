using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KeyCollector.Project;
using KeyCollector.Project.Models;

internal sealed class SeasonalityPeriod
{
    public readonly string Grouping;
    public readonly DateTime Start;
    public readonly DateTime End;

    public SeasonalityPeriod(string grouping, DateTime start, DateTime end, bool allowHistoricalDays = false)
    {
        Grouping = grouping;
        Start = start.Date;
        End = end.Date;
        if (End < Start || End >= DateTime.UtcNow.AddHours(3).Date)
            throw new ArgumentException("Конец диапазона должен быть не раньше начала и не позже вчерашнего дня.");

        switch (Grouping)
        {
            case "month":
                if (Start.Day != 1 || End.AddDays(1).Day != 1)
                    throw new ArgumentException("Для группировки по месяцам выбери полные календарные месяцы.");
                break;
            case "week":
                if (Start.DayOfWeek != DayOfWeek.Monday || End.DayOfWeek != DayOfWeek.Sunday || (End - Start).Days < 20)
                    throw new ArgumentException("Для недель выбери минимум три полные недели, с понедельника по воскресенье.");
                break;
            case "day":
                if ((End - Start).Days < 2)
                    throw new ArgumentException("Для дней выбери минимум три дня.");
                if (!allowHistoricalDays && Start < DateTime.UtcNow.AddHours(3).Date.AddDays(-60))
                    throw new ArgumentException("Подневная динамика доступна за последние 60 дней.");
                break;
            default:
                throw new ArgumentException("Неизвестная группировка.");
        }
    }

    internal SeasonalityPeriod AvailableForRequest(DateTime today)
    {
        DateTime oldest = today.Date.AddDays(-60);
        if (Grouping != "day" || Start >= oldest)
            return this;
        if (End < oldest)
            return null;
        return new SeasonalityPeriod("day", oldest, End < oldest.AddDays(2) ? oldest.AddDays(2) : End,
            allowHistoricalDays: true);
    }

    public IEnumerable<DateTime> Dates()
    {
        for (DateTime date = Start; date <= End; date = Grouping == "month" ? date.AddMonths(1) : date.AddDays(Grouping == "week" ? 7 : 1))
            yield return date;
    }

    internal DateTime RequestStart
    {
        get
        {
            // XMLRiver requires at least three complete months for monthly data.
            DateTime earliestOfThree = End.AddDays(1).AddMonths(-3);
            return Grouping == "month" && Start > earliestOfThree ? earliestOfThree : Start;
        }
    }
}

internal static class SeasonalityMasks
{
    public static readonly string[] Defaults = { "QUERY", "\"QUERY\"", "\"!QUERY\"", "\"[!QUERY]\"" };

    internal static bool SupportsDynamics(string query, string grouping)
    {
        return grouping == "day" || !Regex.IsMatch(query ?? "", @"[""!\[\](){|}]|(?:^|\s)-");
    }

    public static string Build(string phrase, string mask)
    {
        if (mask == "QUERY")
            return phrase;
        string normalized = Regex.Replace(phrase.Trim(), @"\s+", " ");
        if (normalized.Length == 0 || Regex.IsMatch(normalized, @"[""!\[\](){|}+]|(?:^|\s)-"))
            throw new InvalidDataException("Для наложения маски нужна фраза без операторов.");
        if (string.IsNullOrWhiteSpace(mask) || !mask.Contains("QUERY"))
            throw new ArgumentException("Пользовательская маска должна содержать QUERY или !QUERY.");
        return Regex.Replace(mask, "!QUERY|QUERY", match => match.Value == "!QUERY"
            ? string.Join(" ", normalized.Split(' ').Select(word => "!" + word))
            : normalized);
    }
}

internal sealed class SeasonalitySeries
{
    public readonly IDictionary<string, long> Values;
    public readonly int PreviousMonth;

    internal SeasonalitySeries(IDictionary<string, long> values, int previousMonth)
    {
        Values = values;
        PreviousMonth = previousMonth;
    }

    internal static SeasonalitySeries FromMonth(DateTime month, int value)
    {
        return new SeasonalitySeries(new Dictionary<string, long> { { DateKey(month), value } }, value);
    }

    public static SeasonalitySeries Parse(string json, SeasonalityPeriod period)
    {
        var root = WordstatData.Json().DeserializeObject(json) as Dictionary<string, object>;
        if (root == null)
            throw new InvalidDataException("XMLRiver вернул неожиданный формат истории.");
        int previousMonth = FrequencyData.Parse(json).Value;
        object raw;
        var graph = root.TryGetValue("graph", out raw) ? raw as Dictionary<string, object> : null;
        var items = graph != null && graph.TryGetValue("tableData", out raw) ? raw as object[] : null;
        if (items == null)
            throw new InvalidDataException("В ответе XMLRiver отсутствует помесячный или другой запрошенный ряд.");
        var expected = new HashSet<string>(period.Dates().Select(DateKey));
        var values = new Dictionary<string, long>();
        foreach (object item in items)
        {
            var row = item as Dictionary<string, object>;
            object timestamp, count;
            long unixTime, value;
            if (row == null || !row.TryGetValue("startTimestamp", out timestamp) ||
                !long.TryParse(Convert.ToString(timestamp, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out unixTime) ||
                !row.TryGetValue("absoluteValue", out count) ||
                !long.TryParse(Convert.ToString(count, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out value))
                throw new InvalidDataException("Некорректная точка в истории XMLRiver.");
            var date = new DateTime(1970, 1, 1).AddMilliseconds(unixTime).AddHours(3).Date;
            string key = DateKey(date);
            if (!expected.Contains(key))
            {
                if (date >= period.Start && date <= period.End)
                    throw new InvalidDataException("Ответ XMLRiver не соответствует запрошенной группировке.");
                continue;
            }
            if (values.ContainsKey(key))
                throw new InvalidDataException("XMLRiver вернул дублирующийся период.");
            values.Add(key, value);
        }
        return new SeasonalitySeries(values, previousMonth);
    }

    public static string DateKey(DateTime date)
    {
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    internal int FrequencyFor(SeasonalityPeriod period)
    {
        int total;
        if (!TryFrequencyFor(period, out total))
            throw new InvalidDataException("Период заполнен не полностью или итог превышает допустимую частоту Key Collector.");
        return total;
    }

    internal bool TryFrequencyFor(SeasonalityPeriod period, out int total, bool allowIncomplete = false)
    {
        total = 0;
        bool hasData = false;
        foreach (var date in period.Dates())
        {
            long value;
            if (!Values.TryGetValue(DateKey(date), out value))
            {
                if (!allowIncomplete)
                    return false;
                continue;
            }
            if (value > int.MaxValue - total)
                return false;
            hasData = true;
            total += (int)value;
        }
        return hasData;
    }

    internal SeasonalitySeries WithPreviousDays(Dictionary<string, long> values)
    {
        return new SeasonalitySeries(values, PreviousMonth);
    }

    internal SeasonalitySeries Within(SeasonalityPeriod period)
    {
        string first = DateKey(period.Start);
        string last = DateKey(period.End);
        var points = Values.Where(point => string.CompareOrdinal(point.Key, first) >= 0 &&
            string.CompareOrdinal(point.Key, last) <= 0);
        return new SeasonalitySeries(points.ToDictionary(point => point.Key, point => point.Value), PreviousMonth);
    }
}

internal sealed class SeasonalityKeyword
{
    public long Id { get; set; }
    public string Phrase { get; set; }
    public string Group { get; set; }
    public long GroupId { get; set; }
    public int MissingFrequencyFields { get; set; }
}

internal sealed class SavedSeasonality
{
    public long KeywordId { get; set; }
    public string RunId { get; set; }
    public string CollectedAt { get; set; }
    public string Phrase { get; set; }
    public string Group { get; set; }
    public string Mask { get; set; }
    public string Query { get; set; }
    public string MaskDisplay
    {
        get { return SeasonalityMasks.SupportsDynamics(Query, Grouping) ? Mask : Mask + " (операторы не учитываются)"; }
    }
    public string Start { get; set; }
    public string End { get; set; }
    public string Regions { get; set; }
    public string RegionNames { get { return RegionPicker.DisplayRegionNames(Regions); } }
    public string Devices { get; set; }
    public string Grouping { get; set; }
    public long? Total { get; set; }
    public string Coverage { get; set; }
    public IDictionary<string, long> Values { get; set; }

    internal static IEnumerable<SavedSeasonality> CombinedLatest(IEnumerable<SavedSeasonality> history, int keywordCount)
    {
        var scopes = history.GroupBy(item => new
        {
            item.Mask, item.Grouping, item.Start, item.End,
            Regions = CanonicalList(item.Regions), Devices = CanonicalList(item.Devices)
        });
        foreach (var scope in scopes)
        {
            var latest = scope.GroupBy(item => item.KeywordId).Select(rows => rows.First()).ToArray();
            if (latest.Length != keywordCount)
                continue;

            var first = latest[0];
            var values = new Dictionary<string, long>();
            var points = first.Points();
            foreach (var point in points)
            {
                if (latest.All(item => item.Values.ContainsKey(point.Date)))
                    values.Add(point.Date, latest.Sum(item => item.Values[point.Date]));
            }
            int expected = points.Count();
            yield return new SavedSeasonality
            {
                CollectedAt = latest.All(item => item.RunId == first.RunId) ? first.CollectedAt : "Разные запуски",
                Mask = scope.Key.Mask, Query = first.Query, Start = scope.Key.Start, End = scope.Key.End,
                Grouping = scope.Key.Grouping, Regions = scope.Key.Regions, Devices = scope.Key.Devices,
                Values = values, Total = values.Count == expected ? (long?)values.Values.Sum() : null,
                Coverage = values.Count + "/" + expected
            };
        }
    }

    private static string CanonicalList(string value)
    {
        return string.Join(",", value.Split(',').OrderBy(item => item, StringComparer.Ordinal));
    }

    internal IEnumerable<SeasonalityPoint> Points()
    {
        var period = new SeasonalityPeriod(Grouping,
            DateTime.ParseExact(Start, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime.ParseExact(End, "yyyy-MM-dd", CultureInfo.InvariantCulture), allowHistoricalDays: true);
        return period.Dates().Select(date =>
        {
            string key = SeasonalitySeries.DateKey(date);
            long value;
            return new SeasonalityPoint { Date = key, Count = Values.TryGetValue(key, out value) ? (long?)value : null };
        }).ToArray();
    }

}

internal sealed class SeasonalityPoint
{
    public string Date { get; set; }
    public long? Count { get; set; }
}

internal sealed class SeasonalityRun
{
    public readonly string Id;
    public readonly string StartedAt;

    internal SeasonalityRun(string id = null, string startedAt = null)
    {
        Id = id ?? Guid.NewGuid().ToString("N");
        StartedAt = startedAt ?? DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
    }
}

internal sealed partial class SeasonalityStore
{
    private readonly IProjectManager project;

    public SeasonalityStore(IProjectManager project)
    {
        this.project = project;
    }

    public List<SeasonalityKeyword> Keywords(bool markedOnly = true)
    {
        var keywords = new List<SeasonalityKeyword>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT k.Id,k.KeyText,g.Header,g.Id FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0" +
                (markedOnly ? " AND k.IsChecked=1" : "") + " ORDER BY g.Header,k.Id";
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    keywords.Add(new SeasonalityKeyword
                    {
                        Id = reader.GetInt64(0), Phrase = reader.GetString(1),
                        Group = reader.GetString(2), GroupId = reader.GetInt64(3)
                    });
        }
        return keywords;
    }

    public List<SeasonalityKeyword> WithMissingFrequencies()
    {
        var keywords = new List<SeasonalityKeyword>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT k.Id,k.KeyText,g.Header,g.Id,
f.XRMonthBase IS NULL,f.XRMonthQuote IS NULL,f.XRMonthExact IS NULL,f.XRMonthMask IS NULL
FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
LEFT JOIN " + XmlRiverFrequencyStore.Table + @" f ON f.KeywordId=k.Id
WHERE k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0
AND (f.XRMonthBase IS NULL OR f.XRMonthQuote IS NULL OR f.XRMonthExact IS NULL OR f.XRMonthMask IS NULL)
ORDER BY g.Header,k.Id";
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                {
                    int missing = 0;
                    for (int i = 0; i < XmlRiverFrequencyStore.MonthFields.Length; i++)
                        if (reader.GetInt64(4 + i) != 0)
                            missing |= 1 << i;
                    keywords.Add(new SeasonalityKeyword
                    {
                        Id = reader.GetInt64(0), Phrase = reader.GetString(1), Group = reader.GetString(2),
                        GroupId = reader.GetInt64(3), MissingFrequencyFields = missing
                    });
                }
        }
        return keywords;
    }

    internal bool IsCurrentKeyword(SeasonalityKeyword keyword)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT 1 FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE k.Id=@id AND k.KeyText=@phrase AND k.GroupId=@group AND k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0";
            Parameter(command, "@id", keyword.Id);
            Parameter(command, "@phrase", keyword.Phrase);
            Parameter(command, "@group", keyword.GroupId);
            return command.ExecuteScalar() != null;
        }
    }

    public SeasonalityRun BeginRun(string id = null, string startedAt = null)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var create = connection.CreateCommand())
        {
            create.CommandText = @"CREATE TABLE IF NOT EXISTS Module_XMLRiverNew_SeasonalityHistory (
RunId TEXT NOT NULL, CollectedAt TEXT NOT NULL,
KeywordId INTEGER NOT NULL REFERENCES Keywords(Id) ON DELETE CASCADE,
Mask TEXT NOT NULL, Query TEXT NOT NULL, Grouping TEXT NOT NULL, StartDate TEXT NOT NULL, EndDate TEXT NOT NULL,
Regions TEXT NOT NULL, Devices TEXT NOT NULL, Series TEXT NOT NULL, Total INTEGER, ExpectedCount INTEGER NOT NULL,
PRIMARY KEY(KeywordId,RunId,Mask))";
            create.ExecuteNonQuery();
        }
        return new SeasonalityRun(id, startedAt);
    }

    internal SeasonalitySeries ReadRunSeries(string id, SeasonalityKeyword keyword, string mask)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT h.Series FROM Module_XMLRiverNew_SeasonalityHistory h
JOIN Keywords k ON k.Id=h.KeywordId WHERE h.RunId=@run AND h.KeywordId=@id AND h.Mask=@mask
AND k.KeyText=@phrase AND k.IsLocked=0";
            Parameter(command, "@run", id);
            Parameter(command, "@id", keyword.Id);
            Parameter(command, "@mask", mask);
            Parameter(command, "@phrase", keyword.Phrase);
            var data = command.ExecuteScalar() as string;
            return data == null ? null : new SeasonalitySeries(WordstatData.Json().Deserialize<Dictionary<string, long>>(data), 0);
        }
    }

    public bool Save(SeasonalityRun run, SeasonalityKeyword keyword, string mask, string query,
        SeasonalityPeriod period, string regions, string devices, SeasonalitySeries series)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var save = connection.CreateCommand())
        {
            save.CommandText = @"INSERT OR IGNORE INTO Module_XMLRiverNew_SeasonalityHistory
(RunId,CollectedAt,KeywordId,Mask,Query,Grouping,StartDate,EndDate,Regions,Devices,Series,Total,ExpectedCount)
SELECT @run,@collected,k.Id,@mask,@query,@grouping,@start,@end,@regions,@devices,@series,@total,@expected
FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE k.Id=@id AND k.KeyText=@phrase AND k.GroupId=@group AND k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0";
            int expected = period.Dates().Count();
            Parameter(save, "@run", run.Id);
            Parameter(save, "@collected", run.StartedAt);
            Parameter(save, "@id", keyword.Id);
            Parameter(save, "@phrase", keyword.Phrase);
            Parameter(save, "@group", keyword.GroupId);
            Parameter(save, "@mask", mask);
            Parameter(save, "@query", query);
            Parameter(save, "@grouping", period.Grouping);
            Parameter(save, "@start", SeasonalitySeries.DateKey(period.Start));
            Parameter(save, "@end", SeasonalitySeries.DateKey(period.End));
            Parameter(save, "@regions", regions);
            Parameter(save, "@devices", devices);
            Parameter(save, "@series", WordstatData.Json().Serialize(series.Values));
            Parameter(save, "@total", series.Values.Count == expected ? (object)series.Values.Values.Sum() : DBNull.Value);
            Parameter(save, "@expected", expected);
            return save.ExecuteNonQuery() == 1;
        }
    }

    internal SeasonalitySeries CompleteFromHistory(SeasonalityKeyword keyword, string mask, string query,
        SeasonalityPeriod period, string regions, string devices, SeasonalitySeries series)
    {
        if (period.Grouping != "day" || series.Values.Count == 0)
            return series;
        var dates = new HashSet<string>(period.Dates().Select(SeasonalitySeries.DateKey));
        if (series.Values.Count == dates.Count)
            return series;
        var merged = new Dictionary<string, long>(series.Values, StringComparer.Ordinal);
        foreach (var point in ArchivedDays(keyword.Id, mask, query, regions, devices, period.Start, period.End))
            if (!merged.ContainsKey(point.Key))
                merged.Add(point.Key, point.Value);
        return series.WithPreviousDays(merged);
    }

    internal Dictionary<string, long> ArchivedDays(long keywordId, string mask, string query, string regions, string devices,
        DateTime start, DateTime end)
    {
        var merged = new Dictionary<string, long>(StringComparer.Ordinal);
        string first = SeasonalitySeries.DateKey(start);
        string last = SeasonalitySeries.DateKey(end);
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT Series FROM Module_XMLRiverNew_SeasonalityHistory
WHERE KeywordId=@id AND Grouping='day' AND Mask=@mask AND Query=@query AND Regions=@regions AND Devices=@devices
AND StartDate<=@end AND EndDate>=@start ORDER BY CollectedAt DESC, rowid DESC";
            Parameter(command, "@id", keywordId);
            Parameter(command, "@mask", mask);
            Parameter(command, "@query", query);
            Parameter(command, "@regions", regions);
            Parameter(command, "@devices", devices);
            Parameter(command, "@start", first);
            Parameter(command, "@end", last);
            var json = WordstatData.Json();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var previous = json.Deserialize<Dictionary<string, long>>(reader.GetString(0));
                    foreach (var point in previous)
                        if (string.CompareOrdinal(point.Key, first) >= 0 && string.CompareOrdinal(point.Key, last) <= 0 &&
                            !merged.ContainsKey(point.Key))
                            merged.Add(point.Key, point.Value);
                }
            }
        }
        return merged;
    }

    public List<SavedSeasonality> Read(int[] keywordIds = null)
    {
        var results = new List<SavedSeasonality>();
        if (keywordIds != null && keywordIds.Length == 0)
            return results;
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT name FROM sqlite_master WHERE type='table'
AND name IN ('Module_XMLRiverNew_Seasonality','Module_XMLRiverNew_SeasonalityHistory')";
            var tables = new HashSet<string>();
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    tables.Add(reader.GetString(0));
            if (tables.Count == 0)
                return results;
            const string columns = "KeywordId,Mask,Query,StartDate,EndDate,Regions,Devices,Grouping,Series,Total,ExpectedCount";
            var selections = new List<string>();
            if (tables.Contains("Module_XMLRiverNew_SeasonalityHistory"))
                selections.Add("SELECT " + columns + ",CollectedAt,RunId FROM Module_XMLRiverNew_SeasonalityHistory");
            if (tables.Contains("Module_XMLRiverNew_Seasonality"))
                selections.Add("SELECT " + columns + ",NULL AS CollectedAt,NULL AS RunId FROM Module_XMLRiverNew_Seasonality");
            command.CommandText = @"SELECT k.KeyText,g.Header,s.Mask,s.Query,s.StartDate,s.EndDate,s.Regions,s.Devices,s.Grouping,s.Series,s.Total,s.ExpectedCount,s.CollectedAt,s.KeywordId,s.RunId
FROM (" + string.Join(" UNION ALL ", selections) + @") s JOIN Keywords k ON k.Id=s.KeywordId JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE g.IsRemoved=0 AND g.IsTrashBin=0" +
                (keywordIds == null ? "" : " AND s.KeywordId IN (" +
                    string.Join(",", keywordIds.Select(id => id.ToString(CultureInfo.InvariantCulture))) + ")") +
                " ORDER BY s.CollectedAt DESC,s.RunId,s.EndDate DESC,g.Header,k.KeyText,s.Mask";
            using (var reader = command.ExecuteReader())
            {
                var json = WordstatData.Json();
                while (reader.Read())
                {
                    var values = json.Deserialize<Dictionary<string, long>>(reader.GetString(9));
                    results.Add(new SavedSeasonality
                    {
                        Phrase = reader.GetString(0), Group = reader.GetString(1), Mask = reader.GetString(2),
                        Query = reader.GetString(3), Start = reader.GetString(4), End = reader.GetString(5),
                        Regions = reader.GetString(6), Devices = reader.GetString(7), Grouping = reader.GetString(8),
                        Values = values, Total = reader.IsDBNull(10) ? (long?)null : reader.GetInt64(10),
                        Coverage = values.Count + "/" + reader.GetInt64(11),
                        CollectedAt = reader.IsDBNull(12) ? "—" : DateTimeOffset.ParseExact(reader.GetString(12), "o", CultureInfo.InvariantCulture)
                            .ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                        KeywordId = reader.GetInt64(13), RunId = reader.IsDBNull(14) ? null : reader.GetString(14)
                    });
                }
            }
        }
        return results;
    }

    private static void Parameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
