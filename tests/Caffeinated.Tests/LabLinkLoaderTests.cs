using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>A build without the link module (the public build): there is no file next to the program, no link, and no message.</summary>
public sealed class LabLinkLoaderTests
{
    [Fact]
    public void No_module_beside_the_program_means_no_link_and_no_note()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-loader-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var data = new CaffeinatedDataLayout(Path.Combine(root, "CaffeinatedData"));
            Assert.Null(LabLinkLoader.LoadFile(Path.Combine(root, LabLinkLoader.FileName), data, out var note));
            Assert.Equal("", note);

            // A file with that name that is not a module: the loader refuses it, and the Lab tab can tell why.
            File.WriteAllBytes(Path.Combine(root, LabLinkLoader.FileName), new byte[] { 1, 2, 3 });
            Assert.Null(LabLinkLoader.LoadFile(Path.Combine(root, LabLinkLoader.FileName), data, out note));
            Assert.Contains("did not load", note);
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public void A_settings_address_must_be_http_or_https_or_empty()
    {
        Assert.Null(LabLinkSettings.Problem("Platform", ""));
        Assert.Null(LabLinkSettings.Problem("Platform", "http://192.0.2.10:3000"));
        Assert.Null(LabLinkSettings.Problem("Platform", "https://toolbox.example"));
        Assert.Contains("not an http://", LabLinkSettings.Problem("Platform", "192.0.2.10:3000"));
        Assert.Contains("not an http://", LabLinkSettings.Problem("Platform", "ftp://x"));
    }
}
