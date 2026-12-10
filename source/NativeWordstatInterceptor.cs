using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using Castle.DynamicProxy;
using KeyCollector.Module.XMLRiver.Models;

public sealed class NativeWordstatInterceptor : IInterceptor
{
	private readonly SimpleClientProvider provider;

	public NativeWordstatInterceptor(IXMLRiverSettings settings)
		: this(new SimpleClientProvider(settings))
	{
	}

	public NativeWordstatInterceptor(SimpleClientProvider provider)
	{
		this.provider = provider;
	}

	public void Intercept(IInvocation invocation)
	{
		try
		{
			Collect(invocation);
		}
		catch (OperationCanceledException)
		{
			Program.Log("native canceled");
			throw;
		}
		catch (ProviderException ex2)
		{
			invocation.ReturnValue = Error(invocation.Method.ReturnType, ex2.Code);
		}
		catch (Exception ex3)
		{
			if (!(ex3 is InvalidDataException) && !(ex3 is ArgumentException) && !(ex3 is FormatException) && !(ex3 is OverflowException) && !(ex3 is IOException))
			{
				throw;
			}
			Program.Log("native invalid response/settings " + ex3.GetType().Name);
			invocation.ReturnValue = Error(invocation.Method.ReturnType, 400);
		}
	}

	private void Collect(IInvocation invocation)
	{
		if (invocation.Method.Name != "GetWordstatData")
		{
			throw new NotSupportedException(invocation.Method.Name);
		}
		CancellationToken token = (CancellationToken)invocation.Arguments[0];
		token.ThrowIfCancellationRequested();
		string query = (string)invocation.Arguments[1];
		int num = (int)invocation.Arguments[2];
		string text = invocation.Arguments[3].ToString();
		int[] array = (int[])invocation.Arguments[4];
		Program.Log("native request page=" + num + " device=" + text);
		if (num < 1 || num > 100)
		{
			throw new ArgumentOutOfRangeException("page");
		}
		string device;
		switch (text.ToLowerInvariant())
		{
		case "all":
			device = "";
			break;
		case "desktop":
			device = "desktop";
			break;
		case "mobile":
			device = "phone,tablet";
			break;
		case "phone":
		case "cellphoneonly":
			device = "phone";
			break;
		case "tablet":
		case "tabletonly":
			device = "tablet";
			break;
		default:
			throw new NotSupportedException("Unsupported Wordstat device: " + text);
		}
		XmlRiverClient client = provider.Client;
		WordstatData wordstatData = client.Fetch(query, (array == null) ? "" : string.Join(",", array), device, token);
		token.ThrowIfCancellationRequested();
		Dictionary<string, long> dictionary = WordstatData.Page(wordstatData.Popular, num);
		Dictionary<string, long> dictionary2 = WordstatData.Page(wordstatData.Associations, num);
		Type returnType = invocation.Method.ReturnType;
		object obj = Activator.CreateInstance(returnType);
		Set(returnType, obj, "LeftColumnData", dictionary);
		Set(returnType, obj, "RightColumnData", dictionary2);
		Set(returnType, obj, "HasNextPage", num < wordstatData.Pages);
		Set(returnType, obj, "MaxPageIndex", new int?(wordstatData.Pages));
		Set(returnType, obj, "Status", Enum.Parse(returnType.GetProperty("Status").PropertyType, "Completed"));
		invocation.ReturnValue = obj;
		Program.Log("native completed left=" + dictionary.Count + " right=" + dictionary2.Count);
	}

	private static void Set(Type type, object target, string property, object value)
	{
		type.GetProperty(property).SetValue(target, value, null);
	}

	public static object Error(Type resultType, int code)
	{
		string text;
		switch (code)
		{
		default:
			text = "NetworkError";
			break;
		case 200:
			text = "LowBalance";
			break;
		case 115:
			text = "TooOftenStrict";
			break;
		case 110:
			text = "TooOften";
			break;
		case 101:
			text = "TemporaryUnavailable";
			break;
		case 42:
		case 45:
		case 400:
			text = "BadAccessURL";
			break;
		case 31:
			text = "UnknownUser";
			break;
		case 2:
			text = "EmptyQuery";
			break;
		}
		string value = text;
		object obj = Activator.CreateInstance(resultType);
		Type propertyType = resultType.GetProperty("Error").PropertyType;
		ConstructorInfo constructorInfo = propertyType.GetConstructors()[0];
		object value2 = constructorInfo.Invoke(new object[2]
		{
			Enum.Parse(constructorInfo.GetParameters()[0].ParameterType, value),
			"XMLRiver: ошибка " + code + ". Проверьте ключ, баланс и лимиты сервиса; подробности в adapter.log."
		});
		Set(resultType, obj, "Status", Enum.Parse(resultType.GetProperty("Status").PropertyType, "Error"));
		Set(resultType, obj, "Error", value2);
		Set(resultType, obj, "LeftColumnData", new Dictionary<string, long>());
		Set(resultType, obj, "RightColumnData", new Dictionary<string, long>());
		Program.Log("native error=" + code);
		return obj;
	}
}
