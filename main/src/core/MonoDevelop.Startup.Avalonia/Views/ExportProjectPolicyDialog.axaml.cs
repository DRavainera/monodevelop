using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>Port of the GTK ExportProjectPolicyDialog: save policies as a set or file.</summary>
public partial class ExportProjectPolicyDialog : Window
{
	readonly PolicySetModel source;

	public ExportProjectPolicyDialog (PolicySetModel source, string defaultName)
	{
		this.source = source;
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);
		NameBox!.Text = defaultName + ".mdpolicy";
		FileBox!.Text = Path.Combine (PolicySetModel.PoliciesDirectory, defaultName + ".mdpolicy");

		RadioCustom!.IsCheckedChanged += (_, _) => Update ();
		RadioFile!.IsCheckedChanged += (_, _) => Update ();
		NameBox!.TextChanged += (_, _) => Update ();
		BrowseButton!.Click += Browse;
		OkButton!.Click += (_, _) => {
			try {
				if (RadioCustom!.IsChecked == true) {
					var set = new PolicySetModel {
						Name = Path.GetFileNameWithoutExtension (NameBox!.Text ?? defaultName),
						Id = Path.GetFileNameWithoutExtension (NameBox.Text ?? defaultName),
					};
					set.CopyFrom (source);
					set.Name = Path.GetFileNameWithoutExtension (NameBox.Text ?? defaultName);
					set.Save (Path.Combine (PolicySetModel.PoliciesDirectory, set.Id + ".mdpolicy.xml"));
				} else {
					Directory.CreateDirectory (Path.GetDirectoryName (FileBox!.Text!)!);
					source.Save (FileBox!.Text!);
				}
				Close (true);
			} catch (System.Exception ex) {
				SummaryText!.Text = ex.Message;
			}
		};
		CancelButton!.Click += (_, _) => Close (false);
		Update ();
	}

	async void Browse (object? sender, RoutedEventArgs e)
	{
		var file = await StorageProvider.SaveFilePickerAsync (new Avalonia.Platform.Storage.FilePickerSaveOptions {
			Title = "Export Policy",
			SuggestedFileName = Path.GetFileName (FileBox!.Text ?? "Policy.mdpolicy"),
		});
		if (file is not null)
			FileBox!.Text = file.Path.LocalPath;
		Update ();
	}

	void Update ()
	{
		bool custom = RadioCustom!.IsChecked == true;
		NameBox!.IsEnabled = custom;
		FileBox!.IsEnabled = !custom;
		BrowseButton!.IsEnabled = !custom;
		OkButton!.IsEnabled = custom
			? !string.IsNullOrWhiteSpace (NameBox!.Text)
			: !string.IsNullOrWhiteSpace (FileBox!.Text);
	}

	public void QaSetCustom (string name)
	{
		RadioCustom!.IsChecked = true;
		NameBox!.Text = name;
		Update ();
	}

	public void QaSetFile (string file)
	{
		RadioFile!.IsChecked = true;
		FileBox!.Text = file;
		Update ();
	}

	public string QaDump () => $"dialog=ExportProjectPolicy defaultName={Path.GetFileName (FileBox!.Text ?? "")} ok={OkButton!.IsEnabled} custom={RadioCustom!.IsChecked} file={RadioFile!.IsChecked}";
}
