using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

public sealed class WordstatData
{
	public KeyValuePair<string, long>[] Popular;

	public KeyValuePair<string, long>[] Associations;

	public int Pages
	{
		get
		{
			return Math.Max(1, (Math.Max(Popular.Length, Associations.Length) + 49) / 50);
		}
	}

	public static JavaScriptSerializer Json()
	{
		JavaScriptSerializer javaScriptSerializer = new JavaScriptSerializer();
		javaScriptSerializer.MaxJsonLength = 16000000;
		return javaScriptSerializer;
	}

	public static WordstatData Parse(string json)
	{
		Dictionary<string, object> dictionary = Json().DeserializeObject(json) as Dictionary<string, object>;
		if (dictionary == null)
		{
			throw new InvalidDataException("Expected a Wordstat JSON object");
		}
		CheckProviderError(dictionary);
		WordstatData wordstatData = new WordstatData();
		wordstatData.Popular = Rows(dictionary, "popular");
		wordstatData.Associations = Rows(dictionary, "associations");
		return wordstatData;
	}

	public static void CheckProviderError(Dictionary<string, object> data)
	{
		if (data.ContainsKey("error"))
		{
			int result;
			if (!data.ContainsKey("code") || !int.TryParse(Convert.ToString(data["code"], CultureInfo.InvariantCulture), out result))
			{
				result = 500;
			}
			throw new ProviderException(result);
		}
	}

	private static KeyValuePair<string, long>[] Rows(Dictionary<string, object> data, string key)
	{
		object value;
		if (!data.TryGetValue(key, out value) || !(value is object[]))
		{
			throw new InvalidDataException("Missing array: " + key);
		}
		return ((object[])value).Select((object item) =>
		{
			Dictionary<string, object> dictionary = item as Dictionary<string, object>;
			long result;
			if (dictionary == null || !dictionary.ContainsKey("text") || !(dictionary["text"] is string) || string.IsNullOrWhiteSpace((string)dictionary["text"]) || !dictionary.ContainsKey("value") || !long.TryParse(Convert.ToString(dictionary["value"], CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out result))
			{
				throw new InvalidDataException("Invalid Wordstat row");
			}
			return new KeyValuePair<string, long>((string)dictionary["text"], result);
		}).ToArray();
	}

	public static Dictionary<string, long> Page(KeyValuePair<string, long>[] rows, int page)
	{
		if (page < 1 || page > 100)
		{
			throw new ArgumentOutOfRangeException("page");
		}
		Dictionary<string, long> dictionary = new Dictionary<string, long>(StringComparer.Ordinal);
		foreach (KeyValuePair<string, long> item in rows.Skip((page - 1) * 50).Take(50))
		{
			dictionary[item.Key] = item.Value;
		}
		return dictionary;
	}

	public static bool TryGetExactFrequency(WordstatData data, string query, out int? frequency)
	{
		frequency = null;
		KeyValuePair<string, long> keyValuePair = data.Popular.FirstOrDefault((KeyValuePair<string, long> item) => string.Equals(item.Key, query, StringComparison.OrdinalIgnoreCase));
		if (string.IsNullOrEmpty(keyValuePair.Key))
		{
			keyValuePair = data.Popular.FirstOrDefault((KeyValuePair<string, long> item) => string.Equals(NormalizeForFrequency(item.Key), NormalizeForFrequency(query), StringComparison.OrdinalIgnoreCase));
		}
		if (string.IsNullOrEmpty(keyValuePair.Key) || keyValuePair.Value > int.MaxValue)
		{
			return false;
		}
		frequency = (int)keyValuePair.Value;
		return true;
	}

	private static string NormalizeForFrequency(string value)
	{
		return new string((value ?? string.Empty).Where((char c) => c != '!' && c != '"').ToArray()).Trim();
	}
}
