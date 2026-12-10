using Castle.DynamicProxy;

public sealed class ExistingKeywordParserFactory : IInterceptor
{
	private readonly SimpleClientProvider provider;

	public ExistingKeywordParserFactory(SimpleClientProvider provider)
	{
		this.provider = provider;
	}

	public void Intercept(IInvocation call)
	{
		if (call.Method.Name != "Create")
		{
			call.Proceed();
			return;
		}
		ExistingKeywordParser parser = new ExistingKeywordParser(call.Arguments[0], provider);
		call.ReturnValue = new ProxyGenerator().CreateInterfaceProxyWithoutTarget(call.Method.ReturnType, new ExistingParserBridge(parser));
		Program.Log("existing-keyword native queue parser created");
	}
}
