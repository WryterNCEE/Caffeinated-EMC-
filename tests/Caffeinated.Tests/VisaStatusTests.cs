using Caffeinated.Drivers;

namespace Caffeinated.Tests;

public class VisaStatusTests
{
    [Fact]
    public void A_known_VISA_status_is_said_in_words_with_its_name_and_code_kept()
    {
        var s = VisaTransport.Describe(unchecked((int)0xBFFF0011));
        Assert.StartsWith("no instrument answers at this address", s);
        Assert.Contains("VI_ERROR_RSRC_NFOUND, 0xBFFF0011", s);
        Assert.Contains("locked by another program", VisaTransport.Describe(unchecked((int)0xBFFF0072)));
    }

    [Fact]
    public void An_unknown_VISA_status_is_still_given_as_its_code()
        => Assert.Equal("VISA status 0xBFFF0999", VisaTransport.Describe(unchecked((int)0xBFFF0999)));
}
