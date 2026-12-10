using System;
using System.IO;
using System.Linq;

public static class MenuIcon
{
	public static string GetUri(string directory)
	{
		byte[] array;
		using (Stream stream = typeof(MenuIcon).Assembly.GetManifestResourceStream("XMLRiverNew.frequency.png"))
		{
			using (MemoryStream memoryStream = new MemoryStream())
			{
				if (stream == null)
				{
					throw new InvalidDataException("Embedded frequency icon missing");
				}
				stream.CopyTo(memoryStream);
				array = memoryStream.ToArray();
			}
		}
		Directory.CreateDirectory(directory);
		string path = Path.Combine(directory, "frequency-v1.2.4.png");
		if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(array))
		{
			File.WriteAllBytes(path, array);
		}
		return new Uri(Path.GetFullPath(path)).AbsoluteUri;
	}
}
