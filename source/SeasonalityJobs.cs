using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal sealed class SeasonalityJob
{
    public string RunId { get; set; }
    public string StartedAt { get; set; }
    public string Grouping { get; set; }
    public string Start { get; set; }
    public string End { get; set; }
    public string Regions { get; set; }
    public string Devices { get; set; }
    public bool PreviousMonth { get; set; }
    public bool UpdateTable { get; set; }
    public bool MissingOnly { get; set; }
    public SeasonalityKeyword[] Rows { get; set; }
    public string[] Masks { get; set; }

    internal SeasonalityPeriod SavedPeriod()
    {
        return new SeasonalityPeriod(Grouping,
            DateTime.ParseExact(Start, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime.ParseExact(End, "yyyy-MM-dd", CultureInfo.InvariantCulture), allowHistoricalDays: true);
    }

    internal IEnumerable<SeasonalityWork> Work()
    {
        var masks = Enumerable.Range(0, Masks.Length).Where(slot => Masks[slot] != null)
            .GroupBy(slot => Masks[slot], StringComparer.Ordinal).ToArray();
        foreach (var row in Rows)
            foreach (var mask in masks)
            {
                var slots = mask.Where(slot => !MissingOnly || (row.MissingFrequencyFields & (1 << slot)) != 0).ToArray();
                if (slots.Length > 0)
                    yield return new SeasonalityWork(row, mask.Key, slots);
            }
    }
}

internal sealed class SeasonalityWork
{
    internal readonly SeasonalityKeyword Row;
    internal readonly string Mask;
    internal readonly int[] Slots;

    internal SeasonalityWork(SeasonalityKeyword row, string mask, int[] slots)
    {
        Row = row;
        Mask = mask;
        Slots = slots;
    }
}

internal sealed class SeasonalityProgress
{
    public int Next { get; set; }
    public int Failed { get; set; }
    public int Incomplete { get; set; }
    public int UpdatedFields { get; set; }
    public int PartialFields { get; set; }
    public int SkippedFields { get; set; }
}

internal sealed class PendingSeasonality
{
    internal readonly SeasonalityJob Job;
    internal readonly SeasonalityProgress Progress;

    internal PendingSeasonality(SeasonalityJob job, SeasonalityProgress progress)
    {
        Job = job;
        Progress = progress;
    }
}

internal sealed partial class SeasonalityStore
{
    internal PendingSeasonality Pending()
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = @"SELECT 1 FROM sqlite_master WHERE type='table' AND name='Module_XMLRiverNew_SeasonalityPending'";
            if (command.ExecuteScalar() == null)
                return null;
            command.CommandText = "SELECT Settings,Progress FROM Module_XMLRiverNew_SeasonalityPending WHERE Slot=1";
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                    return null;
                var json = WordstatData.Json();
                return new PendingSeasonality(json.Deserialize<SeasonalityJob>(reader.GetString(0)),
                    json.Deserialize<SeasonalityProgress>(reader.GetString(1)));
            }
        }
    }

    internal void StartJob(PendingSeasonality pending, string previousRunId)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = @"CREATE TABLE IF NOT EXISTS Module_XMLRiverNew_SeasonalityPending (
Slot INTEGER PRIMARY KEY CHECK(Slot=1),RunId TEXT NOT NULL,Settings TEXT NOT NULL,Progress TEXT NOT NULL)";
            command.ExecuteNonQuery();
            if (previousRunId != null)
            {
                command.CommandText = "DELETE FROM Module_XMLRiverNew_SeasonalityPending WHERE Slot=1 AND RunId=@previous";
                Parameter(command, "@previous", previousRunId);
                command.ExecuteNonQuery();
                command.Parameters.Clear();
            }
            command.CommandText = "INSERT INTO Module_XMLRiverNew_SeasonalityPending VALUES(1,@id,@settings,@progress)";
            var json = WordstatData.Json();
            Parameter(command, "@id", pending.Job.RunId);
            Parameter(command, "@settings", json.Serialize(pending.Job));
            Parameter(command, "@progress", json.Serialize(pending.Progress));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    internal void SaveProgress(PendingSeasonality pending)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE Module_XMLRiverNew_SeasonalityPending SET Progress=@progress WHERE Slot=1 AND RunId=@id";
            Parameter(command, "@progress", WordstatData.Json().Serialize(pending.Progress));
            Parameter(command, "@id", pending.Job.RunId);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The saved XMLRiver task has changed.");
        }
    }

    internal void FinishJob(string runId)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM Module_XMLRiverNew_SeasonalityPending WHERE Slot=1 AND RunId=@id";
            Parameter(command, "@id", runId);
            command.ExecuteNonQuery();
        }
    }
}
