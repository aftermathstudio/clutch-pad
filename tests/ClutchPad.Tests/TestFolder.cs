using System.IO;
using System.Runtime.CompilerServices;

namespace ClutchPad.Tests;

internal static class TestFolder
{
    /// <summary>Keeps the tests away from the real settings. Runs before anything else.</summary>
    [ModuleInitializer]
    internal static void Use()
    {
        Environment.SetEnvironmentVariable("CLUTCHPAD_DATA", Directory.CreateTempSubdirectory("clutchpad-test").FullName);
        Environment.SetEnvironmentVariable("CLUTCHPAD_PORT", "18388");
    }
}
