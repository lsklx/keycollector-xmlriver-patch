using System;
using System.IO;
using System.Windows;

internal static class ToolPreference
{
    internal static void Remember(Window window, string path, Action<string> restore, Func<string> value)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 1024)
                restore(File.ReadAllText(path));
        }
        catch (ArgumentException) { }
        catch (IOException error) { Program.Log("tool preference read failed type=" + error.GetType().Name); }
        catch (UnauthorizedAccessException error) { Program.Log("tool preference read failed type=" + error.GetType().Name); }

        window.Closed += (sender, args) =>
        {
            try
            {
                string text = value();
                if (text != null)
                    Save(path, text);
            }
            catch (ArgumentException) { }
            catch (IOException error) { Program.Log("tool preference write failed type=" + error.GetType().Name); }
            catch (UnauthorizedAccessException error) { Program.Log("tool preference write failed type=" + error.GetType().Name); }
        };
    }

    private static void Save(string path, string value)
    {
        if (File.Exists(path) && File.ReadAllText(path) == value)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, value);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
