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

    public SeasonalityPeriod(string grouping, DateTime start, DateTime end)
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
                break;
            default:
                throw new ArgumentException("Неизвестная группировка.");
        }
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

    private SeasonalitySeries(IDictionary<string, long> values, int previousMonth)
    {
        Values = values;
        PreviousMonth = previousMonth;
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
    public string Phrase { get; set; }
    public string Group { get; set; }
    public string Mask { get; set; }
    public string Query { get; set; }
    public string Start { get; set; }
    public string End { get; set; }
    public string Regions { get; set; }
    public string Devices { get; set; }
    public string Grouping { get; set; }
    public long? Total { get; set; }
    public string Coverage { get; set; }
    public IDictionary<string, long> Values { get; set; }
}

internal sealed class SeasonalityStore
{
    private readonly IProjectManager project;

    public SeasonalityStore(IProjectManager project)
    {
        this.project = project;
    }

    public List<SeasonalityKeyword> Marked()
    {
        var keywords = new List<SeasonalityKeyword>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT k.Id,k.KeyText,g.Header,g.Id FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE k.IsChecked=1 AND k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0 ORDER BY g.Header,k.Id";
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
f.BaseFrequency IS NULL,f.QuoteFrequency IS NULL,f.QuotePointFrequency IS NULL,f.CustomMaskFrequency IS NULL
FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
LEFT JOIN Module_YandexWordstat f ON f.KeywordId=k.Id
WHERE k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0
AND (f.BaseFrequency IS NULL OR f.QuoteFrequency IS NULL OR f.QuotePointFrequency IS NULL OR f.CustomMaskFrequency IS NULL)
ORDER BY g.Header,k.Id";
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                {
                    int missing = 0;
                    for (int i = 0; i < ExistingKeywordRowCollector.Fields.Length; i++)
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

    public void WriteFrequencies(SeasonalityKeyword keyword, IExternalFieldData[] values)
    {
        new ExternalDataProjectWriter(project).Write(new[] { new KeywordData { KeywordId = keyword.Id, Data = values } }, values);
    }

    public bool Save(SeasonalityKeyword keyword, string mask, string query, SeasonalityPeriod period, string regions, string devices, SeasonalitySeries series)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        {
            using (var create = connection.CreateCommand())
            {
                create.CommandText = @"CREATE TABLE IF NOT EXISTS Module_XMLRiverNew_Seasonality (
KeywordId INTEGER NOT NULL REFERENCES Keywords(Id) ON DELETE CASCADE,
Mask TEXT NOT NULL, Query TEXT NOT NULL, Grouping TEXT NOT NULL, StartDate TEXT NOT NULL, EndDate TEXT NOT NULL,
Regions TEXT NOT NULL, Devices TEXT NOT NULL, Series TEXT NOT NULL, Total INTEGER, ExpectedCount INTEGER NOT NULL,
PRIMARY KEY(KeywordId,Mask,Grouping,StartDate,EndDate,Regions,Devices))";
                create.ExecuteNonQuery();
            }
            using (var save = connection.CreateCommand())
            {
                save.CommandText = @"INSERT OR REPLACE INTO Module_XMLRiverNew_Seasonality
(KeywordId,Mask,Query,Grouping,StartDate,EndDate,Regions,Devices,Series,Total,ExpectedCount)
SELECT Id,@mask,@query,@grouping,@start,@end,@regions,@devices,@series,@total,@expected
FROM Keywords WHERE Id=@id AND KeyText=@phrase AND IsLocked=0
AND (@total IS NOT NULL OR NOT EXISTS (
    SELECT 1 FROM Module_XMLRiverNew_Seasonality
    WHERE KeywordId=@id AND Mask=@mask AND Grouping=@grouping
    AND StartDate=@start AND EndDate=@end AND Regions=@regions AND Devices=@devices AND Total IS NOT NULL
))";
                int expected = period.Dates().Count();
                Parameter(save, "@id", keyword.Id);
                Parameter(save, "@phrase", keyword.Phrase);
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
    }

    public List<SavedSeasonality> Read()
    {
        var results = new List<SavedSeasonality>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='Module_XMLRiverNew_Seasonality'";
            if (command.ExecuteScalar() == null)
                return results;
            command.CommandText = @"SELECT k.KeyText,g.Header,s.Mask,s.Query,s.StartDate,s.EndDate,s.Regions,s.Devices,s.Grouping,s.Series,s.Total,s.ExpectedCount
FROM Module_XMLRiverNew_Seasonality s JOIN Keywords k ON k.Id=s.KeywordId JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE g.IsRemoved=0 AND g.IsTrashBin=0 ORDER BY s.EndDate DESC,g.Header,k.KeyText,s.Mask";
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
                        Coverage = values.Count + "/" + reader.GetInt64(11)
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
