using System.ComponentModel;
using System.Diagnostics;

namespace ClutchPad.Core;

/// <summary>Opens web pages and programs the way Windows would.</summary>
public static class Shell
{
    public static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            AppData.Log($"{target} could not be opened: {e.Message}");
        }
    }
}
