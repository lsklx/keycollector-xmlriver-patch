using System;
using System.Threading;
using KeyCollector.Models;
using KeyCollector.Parsing;
using KeyCollector.Parsing.Models;
using KeyCollector.Project.Models;
using KeyCollector.Services.Log;

public sealed class ExistingKeywordParser : BaseParser
{
	private readonly Func<DbTaskKeyword, CancellationToken, bool> collect;

	public ExistingKeywordParser(object context, SimpleClientProvider provider)
		: this(context, new ExistingKeywordRowCollector(context, provider).Collect)
	{
	}

	public ExistingKeywordParser(object context, Func<DbTaskKeyword, CancellationToken, bool> collect)
		: base((IParsingContext)context)
	{
		this.collect = collect;
	}

	protected override void ParsingAction()
	{
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		Program.Log("existing-keyword native queue parser started");
		DbTaskKeyword dbTaskItem;
		while (!IsTaskOrThreadStopped() && ParsingTaskProcessor.GetItemFromTaskParsingQueue(Task.Id, SourceDbTable.Keywords, out dbTaskItem))
		{
			Task.Token.ThrowIfCancellationRequested();
			try
			{
				if (collect(dbTaskItem, Task.Token))
				{
					dbTaskItem.SetReadyStatus(ParsingCompletionType.Ready);
					num++;
				}
				else
				{
					dbTaskItem.SetReadyStatus(ParsingCompletionType.Skipped, "Строка удалена или заблокирована");
					num3++;
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex2)
			{
				num2++;
				dbTaskItem.SetReadyStatus(ParsingCompletionType.Error, "XMLRiver: " + ex2.GetType().Name + "; частоты не записаны");
				Program.Log("existing-keyword row failed keywordId=" + dbTaskItem.KeywordId + " type=" + ex2.GetType().Name);
			}
			ParsingTaskProcessor.UpdateParsingQueue(dbTaskItem);
		}
		Program.Log("existing-keyword native queue finished; succeeded=" + num + " failed=" + num2 + " skipped=" + num3);
		if (num2 > 0)
		{
			LogService.AppendToLog("XMLRiver: не удалось собрать частоты для строк: " + num2 + ". Подробности в отчёте задания и adapter.log.", LogEventType.Error);
		}
	}
}
