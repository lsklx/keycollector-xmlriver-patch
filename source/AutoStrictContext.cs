using System;
using Castle.DynamicProxy;
using KeyCollector.Parsing;
using KeyCollector.Tasks;

public sealed class AutoStrictContext : IInterceptor
{
	private readonly object context;

	private readonly SimpleClientProvider provider;

	private readonly bool existingKeywords;

	private object manager;

	private object dashboardService;

	public AutoStrictContext(object context, SimpleClientProvider provider, bool existingKeywords)
	{
		this.context = context;
		this.provider = provider;
		this.existingKeywords = existingKeywords;
	}

	public void Intercept(IInvocation call)
	{
		if (existingKeywords && call.Method.Name == "get_XMLRiverService")
		{
			if (dashboardService == null)
			{
				dashboardService = new ProxyGenerator().CreateInterfaceProxyWithoutTarget(call.Method.ReturnType, new ExistingKeywordWordstatInterceptor(provider));
			}
			call.ReturnValue = dashboardService;
			return;
		}
		if (call.Method.Name != "get_XMLRiverProjectManager")
		{
			call.Proceed();
			return;
		}
		if (manager == null)
		{
			object obj = SimpleReflection.Get(context, "XMLRiverProjectManager");
			IParsingProjectManager parsingProjectManager = (IParsingProjectManager)SimpleReflection.Get(context, "ProjectManager");
			TaskBase taskBase = (TaskBase)SimpleReflection.Get(context, "Task");
			manager = Activator.CreateInstance(obj.GetType(), parsingProjectManager, new AutoStrictWriterFactory(context, provider, taskBase.Token));
		}
		call.ReturnValue = manager;
	}
}
