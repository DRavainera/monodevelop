using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>Port of the GTK ApplyPolicyDialog: apply a stock/custom set or a file.</summary>
public partial class ApplyPolicyDialog : Window
{
	public ApplyPolicyDialog (IEnumerable<PolicySetModel>? sets = null)
	{
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);

		foreach (var p in (sets ?? PolicySetModel.LoadUserSets ()).OrderBy (p => p.Name))
			PolicyCombo!.Items.Add (new ComboBoxItem { Content = p.Name, Tag = p });
		if (PolicyCombo!.ItemCount > 0)
			PolicyCombo.SelectedIndex = 0;

		RadioSet!.IsCheckedChanged += (_, _) => Update ();
		RadioFile!.IsCheckedChanged += (_, _) => Update ();
		PolicyCombo!.SelectionChanged += (_, _) => Update ();
		BrowseButton!.Click += Browse;
		OkButton!.Click += (_, _) => Close (true);
		CancelButton!.Click += (_, _) => Close (false);
		Update ();
	}

	async void Browse (object? sender, RoutedEventArgs e)
	{
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			Title = "Select Policy File",
			AllowMultiple = false,
			FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("Policy files") { Patterns = new[] { "*.mdpolicy" } } },
		});
		if (files.Count > 0)
			FileBox!.Text = files [0].Path.LocalPath;
		Update ();
	}

	public PolicySetModel? SelectedPolicy {
		get {
			if (RadioFile!.IsChecked == true) {
				if (!File.Exists (FileBox!.Text ?? ""))
					return null;
				try { return PolicySetModel.Load (FileBox.Text!); } catch { return null; }
			}
			return (PolicyCombo?.SelectedItem as ComboBoxItem)?.Tag as PolicySetModel;
		}
	}

	void Update ()
	{
		bool fromFile = RadioFile!.IsChecked == true;
		PolicyCombo!.IsEnabled = !fromFile;
		FileBox!.IsEnabled = fromFile;
		BrowseButton!.IsEnabled = fromFile;
		var p = SelectedPolicy;
		SummaryText!.Text = p is null ? "Please select a policy." : $"Policy: {p.Name} ({p.PolicyCount} entries)";
		OkButton!.IsEnabled = p is not null;
	}

	public void QaSetSet (int index)
	{
		RadioSet!.IsChecked = true;
		if (PolicyCombo!.ItemCount > 0)
			PolicyCombo.SelectedIndex = Math.Min (Math.Max (index, 0), PolicyCombo.ItemCount - 1);
	}

	public void QaSetFile (string file)
	{
		RadioFile!.IsChecked = true;
		FileBox!.Text = file;
		Update ();
	}

	public string QaDump () => $"dialog=ApplyPolicy sets={PolicyCombo!.ItemCount} name={SelectedPolicy?.Name ?? "(none)"} ok={OkButton!.IsEnabled} summary={SummaryText!.Text}";
}
