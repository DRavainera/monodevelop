using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>
/// Port of the GTK ImportProjectPolicyDialog: pick a project from the loaded
/// solution and import its policy set. In the Avalonia shell projects are tracked
/// as paths, so the source is the .mdpolicy file next to the selected project.
/// </summary>
public partial class ImportProjectPolicyDialog : Window
{
	public ImportProjectPolicyDialog (IEnumerable<string>? solutionPaths = null)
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

		NameBox!.TextChanged += (_, _) => UpdateOk ();
		ProjectTree!.SelectionChanged += (_, _) => UpdateOk ();
		OkButton!.Click += (_, _) => Close (true);
		CancelButton!.Click += (_, _) => Close (false);
		UpdateOk ();
	}

	public string PolicyName => NameBox!.Text?.Trim () ?? "";

	public string? SelectedProject => (ProjectTree?.SelectedItem as TreeViewItem)?.Tag as string;

	public PolicySetModel? SelectedPolicies {
		get {
			if (SelectedProject is null)
				return null;
			var file = Path.Combine (Path.GetDirectoryName (SelectedProject)!, Path.GetFileNameWithoutExtension (SelectedProject) + ".mdpolicy");
			if (!File.Exists (file))
				return null;
			try {
				return PolicySetModel.Load (file);
			} catch { return null; }
		}
	}

	void UpdateOk ()
	{
		OkButton!.IsEnabled = SelectedProject is not null && !string.IsNullOrWhiteSpace (PolicyName);
	}

	public void QaSet (string name, int solutionIndex, int projectIndex)
	{
		NameBox!.Text = name;
		var sln = ProjectTree!.Items.OfType<TreeViewItem> ().ElementAtOrDefault (solutionIndex);
		var project = sln?.Items.OfType<TreeViewItem> ().ElementAtOrDefault (projectIndex);
		if (project is not null)
			ProjectTree.SelectedItem = project;
	}

	public string QaDump () {
		int solutions = ProjectTree!.Items.OfType<TreeViewItem> ().Count ();
		int projects = ProjectTree.Items.OfType<TreeViewItem> ().Sum (s => s.Items.OfType<TreeViewItem> ().Count ());
		var p = SelectedPolicies;
		return $"dialog=ImportProjectPolicy solutions={solutions} projects={projects} name={PolicyName} selected={SelectedName} policies={p?.PolicyCount ?? -1} ok={OkButton!.IsEnabled}";
	}

	string SelectedName => SelectedProject is null ? "" : Path.GetFileNameWithoutExtension (SelectedProject);
}
