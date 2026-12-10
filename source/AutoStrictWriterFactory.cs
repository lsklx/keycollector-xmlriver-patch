using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using KeyCollector.Project;

public sealed class AutoStrictWriterFactory : IExternalDataProjectWriterFactory
{
	private readonly object context;

	private readonly SimpleClientProvider provider;

	private readonly CancellationToken token;

	public AutoStrictWriterFactory(object context, SimpleClientProvider provider, CancellationToken token)
	{
		this.context = context;
		this.provider = provider;
		this.token = token;
	}

	public IExternalDataProjectWriter Create(IProjectManager project)
	{
		return new AutoStrictWriter(project, new ExternalDataProjectWriter(project), (string query, string regions, string device, CancellationToken cancel) => provider.Client.FetchFrequency(query, regions, device, cancel).Value, (int group) =>
		{
			object target = SimpleReflection.Get(context, "Preferences");
			object obj = SimpleReflection.Get(target, "SettingsProvider");
			MethodInfo methodInfo = obj.GetType().GetInterfaces().Concat(new Type[1] { obj.GetType() })
				.SelectMany((Type t) => t.GetMethods())
				.First((MethodInfo m) => m.Name == "GetKeywordGroupCustomizedOrProjectDefaultSettings" && m.GetParameters().Length == 1);
			object target2 = methodInfo.Invoke(obj, new object[1] { group });
			return new string[2]
			{
				((string)SimpleReflection.Get(SimpleReflection.Get(target2, "RegionSettings"), "RegionsParameter")) ?? "",
				SimpleReflection.Device(SimpleReflection.Get(target2, "DbMode"))
			};
		}, token);
	}
}
