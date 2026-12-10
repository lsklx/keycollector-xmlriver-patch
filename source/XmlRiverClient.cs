using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web;

public sealed class XmlRiverClient
{
	private sealed class Entry
	{
		public DateTime Time = DateTime.UtcNow;

		public WordstatData Data;
	}

	private sealed class FrequencyEntry
	{
		public DateTime Time = DateTime.UtcNow;

		public FrequencyData Data;
	}

	private readonly Settings settings;

	private readonly SemaphoreSlim slots;

	private readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>();

	private readonly ConcurrentDictionary<string, FrequencyEntry> frequencyCache = new ConcurrentDictionary<string, FrequencyEntry>();

	public XmlRiverClient(Settings settings)
	{
		if (settings.MaxConcurrent < 1 || settings.MaxConcurrent > 10 || settings.Attempts < 1 || settings.Attempts > 3 || settings.TimeoutSeconds < 5 || settings.TimeoutSeconds > 120)
		{
			throw new InvalidDataException("Invalid XMLRiver connection settings");
		}
		BuildUri(settings.UpstreamUrl, "test", "", "");
		this.settings = settings;
		slots = new SemaphoreSlim(settings.MaxConcurrent);
		ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
	}

	public static Uri BuildUri(string url, string query, string regions, string device)
	{
		return BuildUri(url, query, regions, device, "words");
	}

	public static Uri BuildUri(string url, string query, string regions, string device, string pageType)
	{
		if (pageType != "words" && pageType != "history")
		{
			throw new ArgumentException("Unsupported page type");
		}
		Uri result;
		if (!Uri.TryCreate(url, UriKind.Absolute, out result) || !string.Equals(result.Host, "xmlriver.com", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(result.UserInfo) || (result.AbsolutePath != "/wordstat/json" && result.AbsolutePath != "/wordstat/new/json"))
		{
			throw new InvalidDataException("Use the Wordstat API URL from your XMLRiver account");
		}
		if (string.IsNullOrWhiteSpace(query) || query.Length > 4096 || query.IndexOfAny(new char[3] { '\r', '\n', '\0' }) >= 0)
		{
			throw new ProviderException(2);
		}
		if (regions.Length > 1024 || regions.Any((char c) => (c < '0' || c > '9') && c != ',') || device.Split(',').Any((string d) => d != "" && d != "desktop" && d != "phone" && d != "tablet"))
		{
			throw new ProviderException(400);
		}
		NameValueCollection nameValueCollection = HttpUtility.ParseQueryString(result.Query);
		if (string.IsNullOrWhiteSpace(nameValueCollection["user"]) || string.IsNullOrWhiteSpace(nameValueCollection["key"]))
		{
			throw new ProviderException(42);
		}
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		dictionary.Add("user", nameValueCollection["user"]);
		dictionary.Add("key", nameValueCollection["key"]);
		dictionary.Add("query", query);
		dictionary.Add("regions", regions);
		dictionary.Add("device", device);
		dictionary.Add("pagetype", pageType);
		Dictionary<string, string> source = dictionary;
		UriBuilder uriBuilder = new UriBuilder("https", "xmlriver.com");
		uriBuilder.Path = "/wordstat/new/json";
		uriBuilder.Query = string.Join("&", source.Select((KeyValuePair<string, string> p) => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
		return uriBuilder.Uri;
	}

	public WordstatData Fetch(string query, string regions, string device, CancellationToken token)
	{
		Uri uri = BuildUri(settings.UpstreamUrl, query, regions, device);
		string key = query + "\n" + regions + "\n" + device;
		token.ThrowIfCancellationRequested();
		Entry value;
		if (cache.TryGetValue(key, out value) && value.Time > DateTime.UtcNow.AddMinutes(-10.0))
		{
			return value.Data;
		}
		slots.Wait(token);
		try
		{
			if (cache.TryGetValue(key, out value) && value.Time > DateTime.UtcNow.AddMinutes(-10.0))
			{
				return value.Data;
			}
			WordstatData wordstatData = Download(uri, token, WordstatData.Parse);
			if (cache.Count >= 128)
			{
				cache.Clear();
			}
			cache[key] = new Entry
			{
				Data = wordstatData
			};
			return wordstatData;
		}
		finally
		{
			slots.Release();
		}
	}

	public FrequencyData FetchFrequency(string query, string regions, string device, CancellationToken token)
	{
		Uri uri = BuildUri(settings.UpstreamUrl, query, regions, device, "history");
		string key = query + "\n" + regions + "\n" + device;
		token.ThrowIfCancellationRequested();
		FrequencyEntry value;
		if (frequencyCache.TryGetValue(key, out value) && value.Time > DateTime.UtcNow.AddMinutes(-10.0))
		{
			return value.Data;
		}
		slots.Wait(token);
		try
		{
			if (frequencyCache.TryGetValue(key, out value) && value.Time > DateTime.UtcNow.AddMinutes(-10.0))
			{
				return value.Data;
			}
			FrequencyData frequencyData = Download(uri, token, FrequencyData.Parse);
			token.ThrowIfCancellationRequested();
			if (frequencyCache.Count >= 128)
			{
				frequencyCache.Clear();
			}
			frequencyCache[key] = new FrequencyEntry
			{
				Data = frequencyData
			};
			Program.Log("frequency success source=history.totalValue period=previous_calendar_month");
			return frequencyData;
		}
		finally
		{
			slots.Release();
		}
	}

    internal static Uri BuildSeasonalityUri(string url, string query, string regions, string device, SeasonalityPeriod period)
    {
        var uri = new UriBuilder(BuildUri(url, query, regions, device, "history"));
        uri.Query = uri.Query.TrimStart('?') +
            "&period=" + period.Grouping +
            "&start=" + period.RequestStart.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) +
            "&end=" + period.End.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return uri.Uri;
    }

    internal SeasonalitySeries FetchSeasonality(string query, string regions, string device, SeasonalityPeriod period, CancellationToken token)
    {
        var uri = BuildSeasonalityUri(settings.UpstreamUrl, query, regions, device, period);
        slots.Wait(token);
        try
        {
            return Download(uri, token, text => SeasonalitySeries.Parse(text, period));
        }
        finally
        {
            slots.Release();
        }
    }

    internal QuickSerpPage FetchSerpPage(QuickSerpRequest request, string query, int page, CancellationToken token)
    {
        var uri = request.BuildUri(settings.UpstreamUrl, query, page);
        slots.Wait(token);
        try
        {
            return Download(uri, token, text => QuickSerpPage.Parse(text, page * request.PageSize));
        }
        finally
        {
            slots.Release();
        }
    }

	public static string FixtureName(string query, string regions, string device, string pageType)
	{
		using (SHA256 sHA = SHA256.Create())
		{
			return BitConverter.ToString(sHA.ComputeHash(Encoding.UTF8.GetBytes(pageType + "\n" + query + "\n" + regions + "\n" + device))).Replace("-", "").ToLowerInvariant() + ".json";
		}
	}

	private T Download<T>(Uri uri, CancellationToken token, Func<string, T> parse)
	{
		token.ThrowIfCancellationRequested();
		if (!string.IsNullOrWhiteSpace(settings.OfflineFixtureDirectory))
		{
			NameValueCollection nameValueCollection = HttpUtility.ParseQueryString(uri.Query);
            string mode = nameValueCollection["pagetype"];
            string region = nameValueCollection["regions"];
            if (mode == null)
            {
                mode = uri.AbsolutePath + ":" + nameValueCollection["page"] + ":" + nameValueCollection["groupby"] +
                    ":" + nameValueCollection["domain"] + ":" + nameValueCollection["lang"];
                region = nameValueCollection["lr"];
            }
            if (nameValueCollection["period"] != null)
                mode += ":" + nameValueCollection["period"] + ":" + nameValueCollection["start"] + ":" + nameValueCollection["end"];
			string text = Path.Combine(settings.OfflineFixtureDirectory, FixtureName(nameValueCollection["query"], region, nameValueCollection["device"], mode));
			if (!File.Exists(text))
			{
				throw new InvalidDataException("No offline fixture for this query, region, device and mode");
			}
			if (new FileInfo(text).Length > 16000000)
			{
				throw new InvalidDataException("Fixture too large");
			}
			Program.Log("offline fixture mode=" + nameValueCollection["pagetype"] + "; no network request");
			string result = File.ReadAllText(text, new UTF8Encoding(false, true));
			token.ThrowIfCancellationRequested();
			return parse(result);
		}
		if (!settings.AllowLiveRequests)
		{
			throw new ProviderException(901);
		}
		for (int i = 1; i <= settings.Attempts; i++)
		{
			token.ThrowIfCancellationRequested();
			try
			{
				HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create(uri);
				httpWebRequest.Proxy = null;
				httpWebRequest.Timeout = settings.TimeoutSeconds * 1000;
				httpWebRequest.ReadWriteTimeout = httpWebRequest.Timeout;
				httpWebRequest.AllowAutoRedirect = false;
				httpWebRequest.UserAgent = "KeyCollector-XMLRiver-New/1.1";
				using (token.Register(httpWebRequest.Abort))
				{
					using (HttpWebResponse httpWebResponse = (HttpWebResponse)httpWebRequest.GetResponse())
					{
						using (StreamReader streamReader = new StreamReader(httpWebResponse.GetResponseStream(), new UTF8Encoding(false, true)))
						{
							if (httpWebResponse.StatusCode != HttpStatusCode.OK)
							{
								throw new InvalidDataException("Unexpected HTTP status");
							}
							char[] array = new char[8192];
							StringBuilder stringBuilder = new StringBuilder();
							int num;
							while ((num = streamReader.Read(array, 0, array.Length)) > 0)
							{
								token.ThrowIfCancellationRequested();
								if (stringBuilder.Length + num > 16000000)
								{
									throw new InvalidDataException("Response too large");
								}
								stringBuilder.Append(array, 0, num);
							}
							T parsed = parse(stringBuilder.ToString());
							Program.Log("upstream success attempt=" + i);
							return parsed;
						}
					}
				}
			}
			catch (ProviderException ex)
			{
				Program.Log("provider error=" + ex.Code + " attempt=" + i);
				if ((ex.Code != 101 && ex.Code != 110 && ex.Code != 500) || i == settings.Attempts)
				{
					throw;
				}
			}
			catch (WebException ex2)
			{
				token.ThrowIfCancellationRequested();
				HttpWebResponse httpWebResponse2 = ex2.Response as HttpWebResponse;
				int num2 = (int)((httpWebResponse2 != null) ? httpWebResponse2.StatusCode : ((HttpStatusCode)0));
				if (httpWebResponse2 != null)
				{
					httpWebResponse2.Dispose();
				}
				Program.Log(string.Concat("HTTP=", num2, " network=", ex2.Status, " attempt=", i));
				if ((num2 < 500 && ex2.Status != WebExceptionStatus.Timeout && ex2.Status != WebExceptionStatus.ConnectFailure && ex2.Status != WebExceptionStatus.NameResolutionFailure && ex2.Status != WebExceptionStatus.ConnectionClosed) || i == settings.Attempts)
				{
					int code;
					switch (num2)
					{
					default:
						code = 500;
						break;
					case 401:
					case 403:
						code = 42;
						break;
					case 429:
						code = 115;
						break;
					}
					throw new ProviderException(code);
				}
			}
			if (token.WaitHandle.WaitOne(i * 2000))
			{
				token.ThrowIfCancellationRequested();
			}
		}
		throw new ProviderException(500);
	}
}
