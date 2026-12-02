using Caffeinated.SelfTest;

namespace Caffeinated.Tests;

/// <summary>The validation record that an operator runs before the acceptance of a release must itself pass here.</summary>
public class ValidationCommandTests
{
    [Fact]
    public async Task Every_validation_check_passes_on_this_build_except_the_release_gate()
    {
        var checks = await ValidationCommand.RunChecksAsync();
        // the release gate depends on how this test build was made (tagged? clean tree?), not on the code
        var failed = checks.Where(c => !c.Ok && !c.Name.StartsWith("release build")).ToList();
        Assert.True(failed.Count == 0, string.Join(Environment.NewLine, failed.Select(f => $"{f.Area} / {f.Name}: expected {f.Expected}, actual {f.Actual}")));
        Assert.True(checks.Count >= 30, $"only {checks.Count} checks");

        var text = ValidationCommand.Render(checks);
        Assert.Contains("Caffeinated EMC software validation record", text);
        Assert.Contains("[ OK ] uniformity", text);
    }
}
