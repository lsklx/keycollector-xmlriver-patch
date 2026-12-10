using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

public static class SimpleReflection
{
	public static object Get(object target, string name)
	{
		foreach (Type item in target.GetType().GetInterfaces().Concat(new Type[1] { target.GetType() }))
		{
			PropertyInfo property = item.GetProperty(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public);
			if (property != null)
			{
				return property.GetValue(target, null);
			}
		}
		throw new MissingMemberException(name);
	}

	public static string Device(object mode)
	{
		switch (mode.ToString().ToLowerInvariant())
		{
		case "all":
			return "";
		case "desktop":
			return "desktop";
		case "mobile":
			return "phone,tablet";
		case "phone":
		case "cellphoneonly":
			return "phone";
		case "tablet":
		case "tabletonly":
			return "tablet";
		default:
			throw new InvalidDataException("Unknown Wordstat device mode");
		}
	}

	public static string StrictQuery(string phrase)
	{
		if (string.IsNullOrWhiteSpace(phrase))
		{
			throw new ArgumentException("Empty phrase");
		}
		string text = Regex.Replace(phrase.Trim(), "\\s+", " ");
		if (text.IndexOfAny(new char[11]
		{
			'"', '!', '[', ']', '|', '(', ')', '+', '\r', '\n',
			'\0'
		}) >= 0)
		{
			throw new ArgumentException("Existing operators");
		}
		return "\"" + string.Join(" ", from word in text.Split(' ')
			select "!" + word) + "\"";
	}
}
