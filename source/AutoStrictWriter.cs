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
	private readonly XmlRiverFrequencyStore frequencies;

	private readonly Func<string, string, string, CancellationToken, int> fetch;

	private readonly Func<int, string[]> scope;

	private readonly CancellationToken token;

	private readonly HashSet<long> completed = new HashSet<long>();

	private readonly object sync = new object();

	public AutoStrictWriter(IProjectManager project, IExternalDataProjectWriter inner, Func<string, string, string, CancellationToken, int> fetch, Func<int, string[]> scope, CancellationToken token)
	{
		this.project = project;
		this.inner = inner;
		frequencies = new XmlRiverFrequencyStore(project);
		this.fetch = fetch;
		this.scope = scope;
		this.token = token;
	}

	public void Write(IEnumerable<KeywordData> data, IExternalFieldData[] fields)
	{
		token.ThrowIfCancellationRequested();
		KeywordData[] array = data.ToArray();
		var nativeFields = fields.Where(field => !IsWordstatField(field)).ToArray();
		if (nativeFields.Length != 0)
		{
			inner.Write(array.Where(row => row.Data != null)
				.Select(row => new KeywordData { KeywordId = row.KeywordId, Data = row.Data.Where(field => !IsWordstatField(field)).ToArray() })
				.Where(row => row.Data.Length != 0), nativeFields);
		}
		lock (sync)
		{
			KeywordData[] array2 = array;
			foreach (KeywordData keywordData in array2)
			{
				var baseField = keywordData.Data == null ? null : keywordData.Data.FirstOrDefault(field =>
					IsWordstatField(field) && field.DbColumnName == "BaseFrequency" && field.Value != null && field.Value != DBNull.Value);
				if (baseField == null || completed.Contains(keywordData.KeywordId))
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
					var month = XmlRiverFrequencyStore.CurrentMonth().AddMonths(-1);
					frequencies.SaveMonth(keywordData.KeywordId, 0, phrase, array3[0], array3[1], month, Convert.ToInt32(baseField.Value));
					int num = fetch(arg2, array3[0], array3[1], token);
					if (num < 0)
					{
						throw new InvalidDataException("Negative frequency");
					}
					token.ThrowIfCancellationRequested();
					frequencies.SaveMonth(keywordData.KeywordId, 2, arg2, array3[0], array3[1], month, num);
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

	private static bool IsWordstatField(IExternalFieldData field)
	{
		return field.DbTableName == "Module_YandexWordstat";
	}
}
