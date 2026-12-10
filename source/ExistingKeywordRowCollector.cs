using System;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using KeyCollector.Project;
using KeyCollector.Project.Models;
using KeyCollector.SQL;

public sealed class ExistingKeywordRowCollector
{
    internal static readonly string[] Fields = { "BaseFrequency", "QuoteFrequency", "QuotePointFrequency", "CustomMaskFrequency" };
	private readonly IProjectManager project;

	private readonly IExternalDataProjectWriter writer;

	private readonly Func<string, string, string, CancellationToken, int> fetch;

	private readonly Func<int, string[]> scope;

	public ExistingKeywordRowCollector(object context, SimpleClientProvider provider)
		: this((IProjectManager)SimpleReflection.Get(context, "ProjectManager"), new ExternalDataProjectWriter((IProjectManager)SimpleReflection.Get(context, "ProjectManager")), (string query, string regions, string device, CancellationToken token) => provider.Client.FetchFrequency(query, regions, device, token).Value, (int group) =>
		{
			object target = SimpleReflection.Get(context, "Preferences");
			object obj = SimpleReflection.Get(target, "SettingsProvider");
			MethodInfo methodInfo = obj.GetType().GetInterfaces().Concat(new Type[1] { obj.GetType() })
				.SelectMany((Type type) => type.GetMethods())
				.First((MethodInfo member) => member.Name == "GetKeywordGroupCustomizedOrProjectDefaultSettings" && member.GetParameters().Length == 1);
			object target2 = methodInfo.Invoke(obj, new object[1] { group });
			return new string[2]
			{
				((string)SimpleReflection.Get(SimpleReflection.Get(target2, "RegionSettings"), "RegionsParameter")) ?? "",
				SimpleReflection.Device(SimpleReflection.Get(target2, "DbMode"))
			};
		})
	{
	}

	public ExistingKeywordRowCollector(IProjectManager project, IExternalDataProjectWriter writer, Func<string, string, string, CancellationToken, int> fetch, Func<int, string[]> scope)
	{
		this.project = project;
		this.writer = writer;
		this.fetch = fetch;
		this.scope = scope;
	}

	public bool Collect(DbTaskKeyword row, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		string text;
		int arg;
		using (DbConnectionProxy dbConnectionProxy = project.SQLProjectHelper.GetSyncConnection())
		{
			using (DbCommand dbCommand = dbConnectionProxy.CreateCommand())
			{
				dbCommand.CommandText = "SELECT KeyText,GroupId FROM Keywords WHERE Id=@id AND IsLocked=0";
				DbParameter dbParameter = dbCommand.CreateParameter();
				dbParameter.ParameterName = "@id";
				dbParameter.Value = row.KeywordId;
				dbCommand.Parameters.Add(dbParameter);
				using (DbDataReader dbDataReader = dbCommand.ExecuteReader())
				{
					if (!dbDataReader.Read())
					{
						return false;
					}
					text = Convert.ToString(dbDataReader[0]);
					arg = Convert.ToInt32(dbDataReader[1]);
				}
			}
		}
		string[] array = scope(arg);
        var queries = SeasonalityMasks.Defaults.Select(mask => SeasonalityMasks.Build(text, mask)).ToArray();
        var values = new IExternalFieldData[Fields.Length];
        for (int i = 0; i < Fields.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            int count = fetch(queries[i], array[0], array[1], token);
            if (count < 0)
                throw new InvalidDataException("Negative frequency");
            values[i] = new ExternalFieldData("Module_YandexWordstat", Fields[i]) { Value = count };
        }
		token.ThrowIfCancellationRequested();
		writer.Write(new KeywordData[1]
		{
			new KeywordData
			{
				KeywordId = row.KeywordId,
				Data = values
			}
		}, values);
		Program.Log("existing-keyword four frequencies saved keywordId=" + row.KeywordId);
		return true;
	}
}
