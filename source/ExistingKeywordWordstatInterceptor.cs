using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Castle.DynamicProxy;

public sealed class ExistingKeywordWordstatInterceptor : IInterceptor
{
	private readonly Func<string, string, string, CancellationToken, int> fetch;

	public ExistingKeywordWordstatInterceptor(SimpleClientProvider provider)
		: this((string q, string r, string d, CancellationToken t) => provider.Client.FetchFrequency(q, r, d, t).Value)
	{
	}

	public ExistingKeywordWordstatInterceptor(Func<string, string, string, CancellationToken, int> fetch)
	{
		this.fetch = fetch;
	}

	public void Intercept(IInvocation call)
	{
		if (call.Method.Name != "GetWordstatData")
		{
			throw new NotSupportedException(call.Method.Name);
		}
		CancellationToken arg = (CancellationToken)call.Arguments[0];
		arg.ThrowIfCancellationRequested();
		try
		{
			string text = (string)call.Arguments[1];
			if ((int)call.Arguments[2] != 1)
			{
				throw new ArgumentOutOfRangeException("page");
			}
			string arg2 = SimpleReflection.Device(call.Arguments[3]);
			int[] array = (int[])call.Arguments[4];
			string arg3 = ((array == null) ? "" : string.Join(",", array));
			int num = fetch(text, arg3, arg2, arg);
			if (num < 0)
			{
				throw new InvalidDataException("Negative frequency");
			}
			arg.ThrowIfCancellationRequested();
			Type returnType = call.Method.ReturnType;
			object obj = Activator.CreateInstance(returnType);
			returnType.GetProperty("LeftColumnData").SetValue(obj, new Dictionary<string, long> { { text, num } }, null);
			returnType.GetProperty("RightColumnData").SetValue(obj, new Dictionary<string, long>(), null);
			returnType.GetProperty("HasNextPage").SetValue(obj, false, null);
			returnType.GetProperty("MaxPageIndex").SetValue(obj, new int?(1), null);
			returnType.GetProperty("Status").SetValue(obj, Enum.Parse(returnType.GetProperty("Status").PropertyType, "Completed"), null);
			call.ReturnValue = obj;
			Program.Log("existing-keyword base frequency received; source=history.totalValue");
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (ProviderException ex2)
		{
			call.ReturnValue = NativeWordstatInterceptor.Error(call.Method.ReturnType, ex2.Code);
		}
		catch (Exception ex3)
		{
			if (!(ex3 is InvalidDataException) && !(ex3 is ArgumentException) && !(ex3 is FormatException) && !(ex3 is OverflowException) && !(ex3 is IOException))
			{
				throw;
			}
			Program.Log("existing-keyword base frequency failed type=" + ex3.GetType().Name + "; value not written");
			call.ReturnValue = NativeWordstatInterceptor.Error(call.Method.ReturnType, 400);
		}
	}
}
