using System.Linq;
using Castle.DynamicProxy;

public sealed class ExistingKeywordQueueCompatibility : IInterceptor
{
	private const string DashboardTask = "KeyCollector.Module.XMLRiver.Tasks.KeywordDashboard.KeywordDashboardParsingTask";

	public void Intercept(IInvocation call)
	{
		if (call.Method.Name == "CreateStatisticsParsingTask" && call.Arguments.Length == 6 && call.Arguments[0] != null && call.Arguments[0].GetType().FullName == "KeyCollector.Module.XMLRiver.Tasks.KeywordDashboard.KeywordDashboardParsingTask" && (bool)call.Arguments[2])
		{
			string[] array = call.Arguments[4] as string[];
			string[] array2 = XmlRiverFrequencyStore.MonthFields.Select(field => XmlRiverFrequencyStore.Table + "." + field).ToArray();
			if (array == null || !array.SequenceEqual(array2))
			{
				call.Arguments[4] = array2;
				Program.Log("existing-keyword queue columns set for four masks");
			}
		}
		call.Proceed();
	}
}
