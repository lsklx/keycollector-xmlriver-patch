using System.IO;
using KeyCollector.Module.XMLRiver.Models;

public sealed class SimpleClientProvider
{
	private readonly IXMLRiverSettings settings;

	private readonly object sync = new object();

	private XmlRiverClient client;

	private string previousUrl;

	public XmlRiverClient Client
	{
		get
		{
			lock (sync)
			{
				if (client == null || previousUrl != this.settings.WordstatAPIURL)
				{
					string directoryName = Path.GetDirectoryName(typeof(NativeWordstatModule).Assembly.Location);
					string path = Path.Combine(directoryName, "xmlriver-new.json");
					Settings settings = (File.Exists(path) ? WordstatData.Json().Deserialize<Settings>(File.ReadAllText(path)) : new Settings());
					if (settings == null)
					{
						throw new InvalidDataException("Empty adapter configuration");
					}
					if (!string.IsNullOrWhiteSpace(settings.OfflineFixtureDirectory))
					{
						settings.OfflineFixtureDirectory = Path.GetFullPath(Path.Combine(directoryName, settings.OfflineFixtureDirectory));
					}
					settings.UpstreamUrl = this.settings.WordstatAPIURL;
					client = new XmlRiverClient(settings);
					previousUrl = this.settings.WordstatAPIURL;
				}
				return client;
			}
		}
	}

	public SimpleClientProvider(IXMLRiverSettings settings)
	{
		this.settings = settings;
	}
}
