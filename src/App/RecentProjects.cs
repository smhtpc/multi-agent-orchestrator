using System.Windows.Shell;
using Orchestrator.Core;

namespace Orchestrator.App;

/// <summary>The recent projects in the menu of the app's taskbar button.</summary>
/// <param name="arguments">What the app needs to be started with besides the project.</param>
class RecentProjects(string arguments)
{
    string _shown = "";

    /// <summary>Call from the window's thread. Does nothing when the list has not changed.</summary>
    public void Show(IEnumerable<Project> newestFirst)
    {
        var projects = newestFirst.Take(10).ToList();
        var state = I18n.T("Son projeler") + "\n" + string.Join("\n", projects.Select(p => p.Id + p.Name + p.Path));
        if (state == _shown) return;
        _shown = state;
        var list = new JumpList();
        foreach (var p in projects)
            list.JumpItems.Add(new JumpTask
            {
                Title = p.Name, Description = p.Path, CustomCategory = I18n.T("Son projeler"),
                ApplicationPath = Environment.ProcessPath, Arguments = arguments + "--project=" + p.Id,
                IconResourcePath = Path.Combine(Environment.SystemDirectory, "imageres.dll"), IconResourceIndex = 3, // A folder.
            });
        list.Apply();
    }
}
