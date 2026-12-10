using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KeyCollector.Project;

internal sealed class QuickSerpJob
{
    public string Id { get; set; }
    public QuickSerpSource Source { get; set; }
    public int Depth { get; set; }
    public string Region { get; set; }
    public string Domain { get; set; }
    public string Language { get; set; }
    public string Device { get; set; }
    public string TargetHost { get; set; }
    public bool IncludeSubdomains { get; set; }
    public SeasonalityKeyword[] Rows { get; set; }

    internal static QuickSerpJob Create(QuickSerpRequest request, SeasonalityKeyword[] rows)
    {
        return new QuickSerpJob
        {
            Id = Guid.NewGuid().ToString("N"), Source = request.Source, Depth = request.Depth,
            Region = request.Region, Domain = request.Domain, Language = request.Language, Device = request.Device,
            TargetHost = request.TargetHost, IncludeSubdomains = request.IncludeSubdomains, Rows = rows
        };
    }

    internal QuickSerpRequest Request()
    {
        return new QuickSerpRequest(Source, Depth, Region, Domain, Language, Device, TargetHost, IncludeSubdomains);
    }
}

internal sealed class PendingQuickSerp
{
    internal readonly QuickSerpJob Job;
    internal int Next;
    internal int Failed;
    internal int Saved { get { return Next - Failed; } }

    internal PendingQuickSerp(QuickSerpJob job)
    {
        Job = job;
    }
}

internal sealed class QuickSerpJobStore
{
    private const string TaskTable = "Module_XMLRiverNew_QuickSerpPending";
    private const string PagesTable = "Module_XMLRiverNew_QuickSerpPages";
    private const string TimingTable = "Module_XMLRiverNew_QuickSerpTiming";
    private readonly IProjectManager project;

    internal QuickSerpJobStore(IProjectManager project)
    {
        this.project = project;
    }

    internal PendingQuickSerp Pending()
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            if (!Exists(command, TaskTable))
                return null;
            SetCommand(command, "SELECT Settings,NextRow,Failed FROM " + TaskTable + " WHERE Slot=1");
            using (var reader = command.ExecuteReader())
                return reader.Read() ? new PendingQuickSerp(WordstatData.Json().Deserialize<QuickSerpJob>(reader.GetString(0)))
                    { Next = reader.GetInt32(1), Failed = reader.GetInt32(2) } : null;
        }
    }

    internal void Start(PendingQuickSerp pending, string previousId)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = @"CREATE TABLE IF NOT EXISTS " + TaskTable + @" (
Slot INTEGER PRIMARY KEY CHECK(Slot=1),RunId TEXT NOT NULL,Settings TEXT NOT NULL,NextRow INTEGER NOT NULL,Failed INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS " + PagesTable + @" (
RunId TEXT NOT NULL,RowIndex INTEGER NOT NULL,PageIndex INTEGER NOT NULL,Page TEXT NOT NULL,PRIMARY KEY(RunId,RowIndex,PageIndex));
CREATE TABLE IF NOT EXISTS " + TimingTable + @" (Source INTEGER PRIMARY KEY,SecondsPerPage REAL NOT NULL);";
            command.ExecuteNonQuery();
            if (previousId != null)
                Remove(command, previousId);
            SetCommand(command, "INSERT INTO " + TaskTable + " VALUES(1,@id,@settings,0,0)",
                "@id", pending.Job.Id, "@settings", WordstatData.Json().Serialize(pending.Job));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    internal Dictionary<int, QuickSerpPage> ReadPages(string runId, int rowIndex)
    {
        var result = new Dictionary<int, QuickSerpPage>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            SetCommand(command, "SELECT PageIndex,Page FROM " + PagesTable + " WHERE RunId=@id AND RowIndex=@row",
                "@id", runId, "@row", rowIndex);
            var json = WordstatData.Json();
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    result.Add(reader.GetInt32(0), json.Deserialize<StoredPage>(reader.GetString(1)).Restore());
        }
        return result;
    }

    internal void SavePage(string runId, int rowIndex, int pageIndex, QuickSerpPage page)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            SetCommand(command, "INSERT OR REPLACE INTO " + PagesTable +
                " SELECT @id,@row,@page,@data FROM " + TaskTable + " WHERE Slot=1 AND RunId=@id",
                "@id", runId, "@row", rowIndex, "@page", pageIndex, "@data", WordstatData.Json().Serialize(StoredPage.From(page)));
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The saved SERP task has changed.");
        }
    }

    internal void Advance(PendingQuickSerp pending, bool failed)
    {
        int next = pending.Next + 1;
        int errors = pending.Failed + (failed ? 1 : 0);
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            SetCommand(command, "UPDATE " + TaskTable + " SET NextRow=@next,Failed=@errors WHERE Slot=1 AND RunId=@id AND NextRow=@row",
                "@id", pending.Job.Id, "@next", next, "@errors", errors, "@row", pending.Next);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The saved SERP task has changed.");
            SetCommand(command, "DELETE FROM " + PagesTable + " WHERE RunId=@id AND RowIndex=@row",
                "@id", pending.Job.Id, "@row", pending.Next);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        pending.Next = next;
        pending.Failed = errors;
    }

    internal int CachedPageCount(string runId)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            SetCommand(command, "SELECT COUNT(*) FROM " + PagesTable + " WHERE RunId=@id", "@id", runId);
            return Convert.ToInt32(command.ExecuteScalar());
        }
    }

    internal void Finish(string id)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            Remove(command, id);
            transaction.Commit();
        }
    }

    internal Dictionary<QuickSerpSource, decimal> ReadTimings()
    {
        var result = new Dictionary<QuickSerpSource, decimal>();
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            if (!Exists(command, TimingTable))
                return result;
            SetCommand(command, "SELECT Source,SecondsPerPage FROM " + TimingTable);
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    result.Add((QuickSerpSource)reader.GetInt32(0), Convert.ToDecimal(reader.GetDouble(1)));
        }
        return result;
    }

    internal void SaveTiming(QuickSerpSource source, decimal seconds)
    {
        using (var connection = project.SQLProjectHelper.GetSyncConnection())
        using (var command = connection.CreateCommand())
        {
            SetCommand(command, "INSERT OR REPLACE INTO " + TimingTable + " VALUES(@source,@seconds)",
                "@source", (int)source, "@seconds", (double)seconds);
            command.ExecuteNonQuery();
        }
    }

    private static void Remove(DbCommand command, string id)
    {
        SetCommand(command, "DELETE FROM " + PagesTable + " WHERE RunId=@id;DELETE FROM " + TaskTable +
            " WHERE Slot=1 AND RunId=@id", "@id", id);
        command.ExecuteNonQuery();
    }

    private static bool Exists(DbCommand command, string table)
    {
        SetCommand(command, "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@table", "@table", table);
        return command.ExecuteScalar() != null;
    }

    private static void SetCommand(DbCommand command, string sql, params object[] parameters)
    {
        command.CommandText = sql;
        command.Parameters.Clear();
        for (int i = 0; i < parameters.Length; i += 2)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = (string)parameters[i];
            parameter.Value = parameters[i + 1];
            command.Parameters.Add(parameter);
        }
    }

    private sealed class StoredPage
    {
        public int Slots { get; set; }
        public long? DocsCount { get; set; }
        public StoredItem[] Items { get; set; }

        internal static StoredPage From(QuickSerpPage page)
        {
            return new StoredPage
            {
                Slots = page.Slots, DocsCount = page.DocsCount,
                Items = page.Items.Select(item => new StoredItem
                {
                    Position = item.Position, Url = item.Url.AbsoluteUri, Title = item.Title, Snippet = item.Snippet
                }).ToArray()
            };
        }

        internal QuickSerpPage Restore()
        {
            return new QuickSerpPage(Items.Select(item =>
                new QuickSerpItem(item.Position, new Uri(item.Url), item.Title, item.Snippet)).ToArray(), Slots, DocsCount);
        }
    }

    private sealed class StoredItem
    {
        public int Position { get; set; }
        public string Url { get; set; }
        public string Title { get; set; }
        public string Snippet { get; set; }
    }
}

internal static class QuickSerpJobRunner
{
    internal static void Collect(QuickSerpJobStore store, PendingQuickSerp pending, Func<SeasonalityKeyword, bool> isCurrentKeyword,
        Action<SeasonalityKeyword, QuickSerpResult> write, Func<QuickSerpRequest, string, int, CancellationToken, QuickSerpPage> fetch,
        Action<int> progress, CancellationToken token)
    {
        var request = pending.Job.Request();
        var rows = pending.Job.Rows;
        for (int i = pending.Next; i < rows.Length; i += 2)
        {
            token.ThrowIfCancellationRequested();
            var batch = Enumerable.Range(i, Math.Min(2, rows.Length - i)).Select(index => Task.Run(() =>
            {
                var row = rows[index];
                if (!isCurrentKeyword(row))
                    return null;

                var cached = store.ReadPages(pending.Job.Id, index);
                try
                {
                    return QuickSerpResult.Collect(request, row.Phrase, (job, query, page, cancellation) =>
                    {
                        QuickSerpPage saved;
                        if (cached.TryGetValue(page, out saved))
                            return saved;
                        var result = fetch(job, query, page, cancellation);
                        store.SavePage(pending.Job.Id, index, page, result);
                        return result;
                    }, token);
                }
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
                bool writeResult = result != null && isCurrentKeyword(rows[i + j]);
                if (writeResult)
                    write(rows[i + j], result);
                store.Advance(pending, !writeResult);
            }
            progress(pending.Saved);
        }
        store.Finish(pending.Job.Id);
    }
}
