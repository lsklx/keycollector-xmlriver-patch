using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using KeyCollector.Project;

internal sealed class XmlRiverFrequencyStore
{
    internal const string Table = "Module_XMLRiverNew_FrequencyGrid";
    private const string GridState = "Module_XMLRiverNew_FrequencyGridState";
    internal static readonly string[] MonthFields = { "XRMonthBase", "XRMonthQuote", "XRMonthExact", "XRMonthMask" };
    internal static readonly string[] YearFields = { "XRYearBase", "XRYearQuote", "XRYearExact", "XRYearMask" };
    internal static readonly string[] CoverageFields = { "XRYearBaseDays", "XRYearQuoteDays", "XRYearExactDays", "XRYearMaskDays" };
    private static readonly string[] GridColumns = Enumerable.Range(0, MonthFields.Length)
        .SelectMany(i => new[] { MonthFields[i], YearFields[i], CoverageFields[i] }).ToArray();
    private readonly IProjectManager project;
    internal static event Action<IProjectManager, long?> GridChanged;

    internal XmlRiverFrequencyStore(IProjectManager project)
    {
        this.project = project;
    }

    internal static DateTime MonthStart(DateTime date)
    {
        return new DateTime(date.Year, date.Month, 1);
    }

    internal static DateTime CurrentMonth()
    {
        return MonthStart(DateTime.UtcNow.AddHours(3));
    }

    internal void Initialize()
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = @"CREATE TABLE IF NOT EXISTS Module_XMLRiverNew_FrequencyScopes (
KeywordId INTEGER NOT NULL REFERENCES Keywords(Id) ON DELETE CASCADE,
Slot INTEGER NOT NULL, Query TEXT NOT NULL, Regions TEXT NOT NULL, Devices TEXT NOT NULL,
PRIMARY KEY(KeywordId,Slot));
CREATE TABLE IF NOT EXISTS Module_XMLRiverNew_FrequencySamples (
KeywordId INTEGER NOT NULL REFERENCES Keywords(Id) ON DELETE CASCADE,
Slot INTEGER NOT NULL, Query TEXT NOT NULL, Regions TEXT NOT NULL, Devices TEXT NOT NULL,
Date TEXT NOT NULL, IsMonth INTEGER NOT NULL, Value INTEGER NOT NULL,
PRIMARY KEY(KeywordId,Slot,Query,Regions,Devices,Date,IsMonth));
CREATE TABLE IF NOT EXISTS " + Table + @" (
KeywordId INTEGER NOT NULL PRIMARY KEY REFERENCES Keywords(Id) ON DELETE CASCADE," +
                string.Join(",", GridColumns.Select(column => column + " INTEGER")) + @");
CREATE TABLE IF NOT EXISTS " + GridState + " (Id INTEGER PRIMARY KEY CHECK(Id=1), Month TEXT NOT NULL);";
            command.ExecuteNonQuery();
            ProjectGrid(command, null, CurrentMonth());
            transaction.Commit();
        }
    }

    internal static string Projection(string currentMonthSql, bool singleKeyword = false)
    {
        var columns = new List<string>();
        const string monthDays = "CAST(strftime('%d',date(Month,'+1 month','-1 day')) AS INTEGER)";
        string frequency = "CASE WHEN DayCount=" + monthDays + " THEN DayValue ELSE COALESCE(MonthValue,DayValue) END";
        for (int i = 0; i < MonthFields.Length; i++)
        {
            string slot = i.ToString(CultureInfo.InvariantCulture);
            columns.Add("MAX(CASE WHEN Slot=" + slot + " AND Month=date(" + currentMonthSql +
                ",'-1 month') THEN " + frequency + " END) AS " + MonthFields[i]);
            columns.Add("SUM(CASE WHEN Slot=" + slot + " THEN " + frequency + " END) AS " + YearFields[i]);
            columns.Add("SUM(CASE WHEN Slot=" + slot +
                " THEN CASE WHEN MonthValue IS NOT NULL THEN " + monthDays + " ELSE DayCount END END) AS " +
                CoverageFields[i]);
        }
        return @"WITH month_rows AS (
SELECT s.KeywordId,s.Slot,substr(s.Date,1,7)||'-01' AS Month,
MAX(CASE WHEN s.IsMonth=1 THEN s.Value END) AS MonthValue,
SUM(CASE WHEN s.IsMonth=0 THEN s.Value END) AS DayValue,
COUNT(CASE WHEN s.IsMonth=0 THEN 1 END) AS DayCount
FROM Module_XMLRiverNew_FrequencySamples s
JOIN Module_XMLRiverNew_FrequencyScopes a ON a.KeywordId=s.KeywordId AND a.Slot=s.Slot
AND a.Query=s.Query AND a.Regions=s.Regions AND a.Devices=s.Devices
WHERE s.Date>=date(" + currentMonthSql + @",'-12 months') AND s.Date<" + currentMonthSql +
            (singleKeyword ? " AND s.KeywordId=@p1" : "") + @"
GROUP BY s.KeywordId,s.Slot,substr(s.Date,1,7))
SELECT KeywordId," + string.Join(",", columns) + " FROM month_rows GROUP BY KeywordId";
    }

    internal void SaveMonth(long keywordId, int slot, string query, string regions, string devices, DateTime month, int value)
    {
        Save(keywordId, new[] { slot }, query, regions, devices, true,
            new Dictionary<string, long> { { SeasonalitySeries.DateKey(MonthStart(month)), value } });
    }

    internal bool SaveSeries(long keywordId, IEnumerable<int> slots, string query, string regions, string devices,
        SeasonalityPeriod period, SeasonalitySeries series, SeasonalityKeyword keyword = null)
    {
        if (period.Grouping == "week" || series.Values.Count == 0)
            return false;
        return Save(keywordId, slots, query, regions, devices, period.Grouping == "month", series.Values, keyword);
    }

    internal bool SaveDays(long keywordId, IEnumerable<int> slots, string query, string regions, string devices,
        IDictionary<string, long> values, SeasonalityKeyword keyword = null)
    {
        return values.Count != 0 && Save(keywordId, slots, query, regions, devices, false, values, keyword);
    }

    private bool Save(long keywordId, IEnumerable<int> slots, string query, string regions, string devices,
        bool isMonth, IDictionary<string, long> values, SeasonalityKeyword keyword = null)
    {
        bool rebuilt;
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            if (keyword != null)
            {
                SetCommand(command, @"SELECT 1 FROM Keywords k JOIN KeywordGroups g ON g.Id=k.GroupId
WHERE k.Id=@p0 AND k.KeyText=@p1 AND k.GroupId=@p2 AND k.IsLocked=0 AND g.IsRemoved=0 AND g.IsTrashBin=0",
                    keywordId, keyword.Phrase, keyword.GroupId);
                if (command.ExecuteScalar() == null)
                    return false;
            }
            foreach (int slot in slots)
            {
                var scope = new object[] { keywordId, slot, query, Canonical(regions), Canonical(devices) };
                Execute(command, @"INSERT OR REPLACE INTO Module_XMLRiverNew_FrequencyScopes
(KeywordId,Slot,Query,Regions,Devices) SELECT Id,@p1,@p2,@p3,@p4 FROM Keywords WHERE Id=@p0 AND IsLocked=0", scope);
                foreach (var value in values)
                    Execute(command, @"INSERT OR REPLACE INTO Module_XMLRiverNew_FrequencySamples
(KeywordId,Slot,Query,Regions,Devices,Date,IsMonth,Value)
SELECT Id,@p1,@p2,@p3,@p4,@p5,@p6,@p7 FROM Keywords WHERE Id=@p0 AND IsLocked=0",
                        scope.Concat(new object[] { value.Key, isMonth ? 1 : 0, value.Value }).ToArray());
            }
            rebuilt = ProjectGrid(command, keywordId, CurrentMonth());
            transaction.Commit();
        }
        var changed = GridChanged;
        if (changed != null)
            changed(project, rebuilt ? (long?)null : keywordId);
        return true;
    }

    private static bool ProjectGrid(DbCommand command, long? keywordId, DateTime month)
    {
        string monthKey = SeasonalitySeries.DateKey(month);
        command.Parameters.Clear();
        command.CommandText = "SELECT Month FROM " + GridState + " WHERE Id=1";
        bool rebuild = !string.Equals(command.ExecuteScalar() as string, monthKey, StringComparison.Ordinal);
        string insert = "INSERT INTO " + Table + " (KeywordId," + string.Join(",", GridColumns) + ") ";
        if (rebuild)
        {
            command.CommandText = "DELETE FROM " + Table;
            command.ExecuteNonQuery();
            Execute(command, insert + Projection("@p0"), monthKey);
            Execute(command, "INSERT OR REPLACE INTO " + GridState + " (Id,Month) VALUES(1,@p0)", monthKey);
        }
        else if (keywordId.HasValue)
        {
            Execute(command, "DELETE FROM " + Table + " WHERE KeywordId=@p0", keywordId.Value);
            Execute(command, insert + Projection("@p0", true), monthKey, keywordId.Value);
        }
        return rebuild;
    }

    internal Dictionary<long, long?[]> ReadGrid(string[] columns, long[] keywordIds)
    {
        var values = new Dictionary<long, long?[]>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            string query = "SELECT KeywordId," + string.Join(",", columns) + " FROM " + Table;
            if (keywordIds.Length == 0)
            {
                command.CommandText = query;
                ReadGridRows(command, columns.Length, values);
            }
            for (int offset = 0; offset < keywordIds.Length; offset += 256)
            {
                var ids = keywordIds.Skip(offset).Take(256)
                    .Select(id => id.ToString(CultureInfo.InvariantCulture));
                command.CommandText = query + " WHERE KeywordId IN (" + string.Join(",", ids) + ")";
                ReadGridRows(command, columns.Length, values);
            }
        }
        return values;
    }

    private static void ReadGridRows(DbCommand command, int columnCount, Dictionary<long, long?[]> values)
    {
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var counts = new long?[columnCount];
                for (int i = 0; i < columnCount; i++)
                    counts[i] = reader.IsDBNull(i + 1) ? (long?)null : reader.GetInt64(i + 1);
                values[reader.GetInt64(0)] = counts;
            }
    }

    private static string Canonical(string ids)
    {
        return string.Join(",", (ids ?? "").Split(',').OrderBy(value => value, StringComparer.Ordinal));
    }

    private static void Execute(DbCommand command, string sql, params object[] values)
    {
        SetCommand(command, sql, values);
        command.ExecuteNonQuery();
    }

    private static void SetCommand(DbCommand command, string sql, params object[] values)
    {
        command.CommandText = sql;
        command.Parameters.Clear();
        for (int i = 0; i < values.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p" + i.ToString(CultureInfo.InvariantCulture);
            parameter.Value = values[i];
            command.Parameters.Add(parameter);
        }
    }
}
