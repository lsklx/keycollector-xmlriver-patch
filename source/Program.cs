using System;
using System.IO;
using System.Text;

public static class Program
{
	private static readonly object sync = new object();

	private static string directory;

	public static void SetLogDirectory(string path)
	{
		directory = path;
		Directory.CreateDirectory(path);
	}

	public static void Log(string message)
	{
		if (directory == null)
		{
			return;
		}
		try
		{
			lock (sync)
			{
				string text = Path.Combine(directory, "adapter.log");
				if (File.Exists(text) && new FileInfo(text).Length > 2000000)
				{
					File.WriteAllText(text, "");
				}
				File.AppendAllText(text, DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine, Encoding.UTF8);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}
}
