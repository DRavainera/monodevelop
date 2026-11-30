using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>
/// Port of the GTK ProjectSelectorDialog restricted to solution/project items.
/// The Avalonia shell tracks the loaded solution as paths, so the tree is built
/// from the .sln/.csproj files instead of IdeApp.Workspace.
/// </summary>
public partial class ProjectSelectorDialog : Window
{
	public ProjectSelectorDialog (IEnumerable<string>? solutionPaths = null)
	{
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);

		foreach (var sln in solutionPaths ?? Enumerable.Empty<string> ()) {
			if (!File.Exists (sln))
				continue;
			var node = new TreeViewItem { Header = Path.GetFileNameWithoutExtension (sln), Tag = sln };
			foreach (var project in Directory.GetFiles (Path.GetDirectoryName (sln)!, "*.csproj")
				.Concat (Directory.GetFiles (Path.GetDirectoryName (sln)!, "*.fsproj")))
				node.Items.Add (new TreeViewItem { Header = Path.GetFileNameWithoutExtension (project), Tag = project });
			ProjectTree!.Items.Add (node);
		}

		ProjectTree!.SelectionChanged += (_, _) => OkButton!.IsEnabled = SelectedItem is not null;
		OkButton!.Click += (_, _) => Close (true);
		CancelButton!.Click += (_, _) => Close (false);
		OkButton!.IsEnabled = false;
	}

	public string? SelectedItem => (ProjectTree?.SelectedItem as TreeViewItem)?.Tag as string;

	public string SelectedName => SelectedItem is null ? "" : Path.GetFileNameWithoutExtension (SelectedItem);

	public void QaSelect (int solutionIndex, int projectIndex)
	{
		var sln = ProjectTree!.Items.OfType<TreeViewItem> ().ElementAtOrDefault (solutionIndex);
		var project = sln?.Items.OfType<TreeViewItem> ().ElementAtOrDefault (projectIndex);
		if (project is not null)
			ProjectTree.SelectedItem = project;
	}

	public string QaDump () {
		int solutions = ProjectTree!.Items.OfType<TreeViewItem> ().Count ();
		int projects = ProjectTree.Items.OfType<TreeViewItem> ().Sum (s => s.Items.OfType<TreeViewItem> ().Count ());
		return $"dialog=ProjectSelector solutions={solutions} projects={projects} selected={SelectedName} ok={OkButton!.IsEnabled}";
	}
}
