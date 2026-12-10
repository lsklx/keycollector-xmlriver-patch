using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using KeyCollector.Project;
using KeyCollector.Project.Models;
using KeyCollector.SQL;

public sealed class AutoStrictWriter : IExternalDataProjectWriter
{
	private readonly IProjectManager project;

	private readonly IExternalDataProjectWriter inner;

	private readonly Func<string, string, string, CancellationToken, int> fetch;

	private readonly Func<int, string[]> scope;

	private readonly CancellationToken token;

	private readonly HashSet<long> completed = new HashSet<long>();

	private readonly object sync = new object();

	public AutoStrictWriter(IProjectManager project, IExternalDataProjectWriter inner, Func<string, string, string, CancellationToken, int> fetch, Func<int, string[]> scope, CancellationToken token)
	{
		this.project = project;
		this.inner = inner;
		this.fetch = fetch;
		this.scope = scope;
		this.token = token;
	}

	public void Write(IEnumerable<KeywordData> data, IExternalFieldData[] fields)
	{
		token.ThrowIfCancellationRequested();
		KeywordData[] array = data.ToArray();
		inner.Write(array, fields);
		lock (sync)
		{
			KeywordData[] array2 = array;
			foreach (KeywordData keywordData in array2)
			{
				if (keywordData.Data == null || !keywordData.Data.Any((IExternalFieldData f) => f.DbTableName == "Module_YandexWordstat" && f.DbColumnName == "BaseFrequency" && f.Value != null) || completed.Contains(keywordData.KeywordId))
				{
					continue;
				}
				token.ThrowIfCancellationRequested();
				try
				{
					string phrase;
					int arg;
					using (DbConnectionProxy dbConnectionProxy = project.SQLProjectHelper.GetSyncConnection())
					{
						using (DbCommand dbCommand = dbConnectionProxy.CreateCommand())
						{
							dbCommand.CommandText = "SELECT KeyText,GroupId FROM Keywords WHERE Id=@id AND IsLocked=0";
							DbParameter dbParameter = dbCommand.CreateParameter();
							dbParameter.ParameterName = "@id";
							dbParameter.Value = keywordData.KeywordId;
							dbCommand.Parameters.Add(dbParameter);
							using (DbDataReader dbDataReader = dbCommand.ExecuteReader())
							{
								if (!dbDataReader.Read())
								{
									continue;
								}
								phrase = Convert.ToString(dbDataReader[0]);
								arg = Convert.ToInt32(dbDataReader[1]);
								goto IL_0161;
							}
						}
					}
					IL_0161:
					string arg2 = SimpleReflection.StrictQuery(phrase);
					string[] array3 = scope(arg);
					int num = fetch(arg2, array3[0], array3[1], token);
					if (num < 0)
					{
						throw new InvalidDataException("Negative frequency");
					}
					token.ThrowIfCancellationRequested();
					ExternalFieldData externalFieldData = new ExternalFieldData("Module_YandexWordstat", "QuotePointFrequency");
					externalFieldData.Value = num;
					ExternalFieldData externalFieldData2 = externalFieldData;
					inner.Write(new KeywordData[1]
					{
						new KeywordData
						{
							KeywordId = keywordData.KeywordId,
							Data = new IExternalFieldData[1] { externalFieldData2 }
						}
					}, new IExternalFieldData[1] { externalFieldData2 });
					completed.Add(keywordData.KeywordId);
					Program.Log("automatic strict frequency saved keywordId=" + keywordData.KeywordId);
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception ex2)
				{
					Program.Log("automatic strict frequency failed keywordId=" + keywordData.KeywordId + " type=" + ex2.GetType().Name + "; existing strict value kept");
				}
			}
		}
	}
}
