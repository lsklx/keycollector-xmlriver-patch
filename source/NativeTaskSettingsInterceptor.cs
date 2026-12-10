using System;
using System.Reflection;
using Castle.DynamicProxy;

public sealed class NativeTaskSettingsInterceptor : IInterceptor
{
	public static void Normalize(object task)
	{
		Type type = task.GetType();
		PropertyInfo property = type.GetProperty("MaxPageIndexToParse");
		PropertyInfo property2 = type.GetProperty("MaxBaseFrequencyWhenParsingKeywords");
		bool flag = false;
		if ((int)property.GetValue(task, null) <= 0)
		{
			property.SetValue(task, 40, null);
			flag = true;
		}
		if ((int)property2.GetValue(task, null) <= 0)
		{
			property2.SetValue(task, 1000000, null);
			flag = true;
		}
		if (flag)
		{
			Program.Log(string.Concat("native task zero limits repaired; pages=", property.GetValue(task, null), " max frequency=", property2.GetValue(task, null)));
		}
	}

	public void Intercept(IInvocation invocation)
	{
		Normalize(invocation.Arguments[0]);
		invocation.Proceed();
	}
}
