using Castle.DynamicProxy;

public sealed class AutoStrictParserFactory : IInterceptor
{
	private readonly SimpleClientProvider provider;

	private readonly bool existingKeywords;

	public AutoStrictParserFactory(SimpleClientProvider provider)
		: this(provider, false)
	{
	}

	public AutoStrictParserFactory(SimpleClientProvider provider, bool existingKeywords)
	{
		this.provider = provider;
		this.existingKeywords = existingKeywords;
	}

	public void Intercept(IInvocation call)
	{
		if (call.Method.Name == "Create")
		{
			object obj = call.Arguments[0];
			call.Arguments[0] = new ProxyGenerator().CreateInterfaceProxyWithTarget(call.Method.GetParameters()[0].ParameterType, obj, new AutoStrictContext(obj, provider, existingKeywords));
		}
		call.Proceed();
	}
}
