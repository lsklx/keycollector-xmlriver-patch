public sealed class Settings
{
	public string UpstreamUrl { get; set; }

	public int MaxConcurrent { get; set; }

	public int Attempts { get; set; }

	public int TimeoutSeconds { get; set; }

	public bool AllowLiveRequests { get; set; }

	public string OfflineFixtureDirectory { get; set; }

	public Settings()
	{
		MaxConcurrent = 2;
		Attempts = 3;
		TimeoutSeconds = 60;
		AllowLiveRequests = true;
	}
}
