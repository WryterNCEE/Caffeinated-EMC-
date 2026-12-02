using System.Globalization;
using System.Runtime.CompilerServices;

namespace Caffeinated.Tests;

/// <summary>
/// CAFFEINATED_TEST_CULTURE=de-DE runs the full suite in a locale that has a comma as its decimal separator
/// (roadmap R-4). CI runs the suite one time in the locale of the machine and one time as de-DE. A number that
/// is parsed, hashed, written or reported through the current culture fails there.
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void Apply()
    {
        // On some PCs, CAFFEINATED_DATA names the data folder of the lab (a bench PC, the PC of a developer). The tests
        // must never write there. Several tests build their folders with CaffeinatedDataLayout.Resolve, and that method
        // obeys that variable before all other things. The variable is cleared for this process. The tests that are
        // ABOUT the variable set their own value.
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

        var name = Environment.GetEnvironmentVariable("CAFFEINATED_TEST_CULTURE");
        if (string.IsNullOrWhiteSpace(name)) return;
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
