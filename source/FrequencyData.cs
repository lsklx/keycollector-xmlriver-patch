using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

public sealed class FrequencyData
{
	public readonly int Value;

	public FrequencyData(int value)
	{
		Value = value;
	}

	public static FrequencyData Parse(string json)
	{
		Dictionary<string, object> dictionary = WordstatData.Json().DeserializeObject(json) as Dictionary<string, object>;
		if (dictionary == null)
		{
			throw new InvalidDataException("Expected frequency JSON object");
		}
		WordstatData.CheckProviderError(dictionary);
		string[] array = new string[3] { "graph", "table", "map" };
		foreach (string key in array)
		{
			object value;
			if (dictionary.TryGetValue(key, out value))
			{
				Dictionary<string, object> dictionary2 = value as Dictionary<string, object>;
				object value2;
				if (dictionary2 != null && dictionary2.TryGetValue("isQueryInvalid", out value2) && value2 is bool && (bool)value2)
				{
					throw new InvalidDataException("Wordstat rejected the frequency query/operators");
				}
			}
		}
		object value3;
		bool flag = dictionary.TryGetValue("totalValue", out value3);
		object value4;
		bool flag2 = dictionary.TryGetValue("TotalValue", out value4);
		if (!flag && !flag2)
		{
			throw new InvalidDataException("Missing totalValue; no zero will be substituted");
		}
		if (flag && flag2 && Convert.ToString(value3, CultureInfo.InvariantCulture) != Convert.ToString(value4, CultureInfo.InvariantCulture))
		{
			throw new InvalidDataException("Conflicting totalValue fields");
		}
		object obj = (flag ? value3 : value4);
		int result;
		if (obj == null || obj is bool || !int.TryParse(Convert.ToString(obj, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out result))
		{
			throw new InvalidDataException("Invalid totalValue or frequency exceeds Key Collector Int32 contract");
		}
		return new FrequencyData(result);
	}
}
