using Avalonia.Controls;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>Small confirmation window used by the policy dialogs (legacy AlertButton).</summary>
public partial class ConfirmDialog : Window
{
	public ConfirmDialog (string title, string message)
	{
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);
		Title = title;
		MessageText!.Text = message;
		OkButton!.Click += (_, _) => Close (true);
		CancelButton!.Click += (_, _) => Close (false);
	}

	public string QaDump () => $"dialog=Confirm title={Title} message={MessageText!.Text} ok={OkButton!.IsEnabled}";
}
