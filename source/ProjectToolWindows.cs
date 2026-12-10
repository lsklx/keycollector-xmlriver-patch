using System.Collections.Generic;
using System.Windows;
using KeyCollector.Project;

internal sealed class ProjectToolWindows
{
    private readonly Dictionary<IProjectManager, Window> windows = new Dictionary<IProjectManager, Window>();

    internal bool TryActivate(IProjectManager project)
    {
        Window window;
        if (!windows.TryGetValue(project, out window))
            return false;
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        return true;
    }

    internal void Show(IProjectManager project, Window window, Window owner)
    {
        if (owner != null)
            window.Owner = owner;
        windows.Add(project, window);
        window.Closed += (sender, args) => windows.Remove(project);
        try
        {
            window.Show();
        }
        catch
        {
            windows.Remove(project);
            throw;
        }
    }

    internal void Close(IProjectManager project)
    {
        Window window;
        if (windows.TryGetValue(project, out window))
            window.Close();
    }
}
