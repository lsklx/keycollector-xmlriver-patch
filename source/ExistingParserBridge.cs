using System;
using Castle.DynamicProxy;
using KeyCollector.Parsing;
using KeyCollector.Tasks;

public sealed class ExistingParserBridge : IInterceptor
{
	private readonly IBaseParser parser;

	public ExistingParserBridge(IBaseParser parser)
	{
		this.parser = parser;
	}

	public void Intercept(IInvocation call)
	{
		if (call.Method.Name == "Start")
		{
			parser.Start((TaskBase)call.Arguments[0]);
			return;
		}
		if (call.Method.Name == "Dispose")
		{
			parser.Dispose();
			return;
		}
		throw new NotSupportedException(call.Method.Name);
	}
}
