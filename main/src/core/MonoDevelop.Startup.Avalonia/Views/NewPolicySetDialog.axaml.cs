using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>Port of the GTK NewPolicySetDialog: name + source set to clone.</summary>
public partial class NewPolicySetDialog : Window
{
	public NewPolicySetDialog () : this (new List<PolicySetModel> ())
	{
	}

	public NewPolicySetDialog (IEnumerable<PolicySetModel> candidates)
	{
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);
		foreach (var p in candidates.OrderBy (p => p.Name, System.StringComparer.CurrentCulture))
			SourceCombo!.Items.Add (new ComboBoxItem { Content = p.Name ?? "", Tag = p });
		NameBox!.TextChanged += (_, _) => UpdateOk ();
		SourceCombo!.SelectionChanged += (_, _) => UpdateOk ();
		OkButton!.Click += (_, _) => Close (true);
		CancelButton!.Click += (_, _) => Close (false);
		UpdateOk ();
	}

	public string PolicyName => NameBox!.Text?.Trim () ?? "";

	public PolicySetModel? SourceSet => (SourceCombo?.SelectedItem as ComboBoxItem)?.Tag as PolicySetModel;

	/// <summary>QA: drive the dialog without a window loop and dump its state.</summary>
	public void QaSet (string name, int sourceIndex = 0)
	{
		NameBox!.Text = name;
		if (SourceCombo!.ItemCount > 0)
			SourceCombo.SelectedIndex = Math.Min (Math.Max (sourceIndex, 0), SourceCombo.ItemCount - 1);
	}

	public string QaDump () => $"dialog=NewPolicySet sources={SourceCombo!.ItemCount} name={PolicyName} source={SourceSet?.Name ?? "(none)"} ok={OkButton!.IsEnabled}";

	void UpdateOk ()
	{
		OkButton!.IsEnabled = !string.IsNullOrWhiteSpace (PolicyName) && SourceSet is not null;
	}
}
