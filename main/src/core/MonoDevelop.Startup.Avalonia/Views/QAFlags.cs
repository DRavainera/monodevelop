using System;
using System.Linq;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>QA-only switches used by the policy dialog oracles.</summary>
public static class QAFlags
{
	public static bool PoliciesQaAll => Environment.GetCommandLineArgs ()
		.Any (a => a is "--policies-qa-all" or "--policies");
}
