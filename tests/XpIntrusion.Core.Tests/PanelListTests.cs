using System.Linq;
using XpIntrusion.Core.Config;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class PanelListTests
{
    [Fact]
    public void Entries_are_read_with_names_ports_and_defaults()
    {
        (var entries, string problem) = PanelList.Parse("Warehouse=192.168.1.5; Office=192.168.1.6:7701\n192.168.1.7\r\n  ;  ");

        Assert.Equal(string.Empty, problem);
        Assert.Equal(new[] { ("Warehouse", "192.168.1.5", 7700), ("Office", "192.168.1.6", 7701), ("192.168.1.7", "192.168.1.7", 7700) },
            entries!.Select(e => (e.Name, e.Host, e.Port)));
    }

    [Theory]
    [InlineData("A=192.168.1.5:99999", "The port in \"A=192.168.1.5:99999\" must be a number from 1 to 65535.")]
    [InlineData("A=", "\"A=\" has no address.")]
    [InlineData("A=192.168.1.5; B=192.168.1.5:7700", "The same address and port is listed twice.")]
    public void A_list_that_cannot_be_understood_says_why(string text, string problem)
    {
        (var entries, string why) = PanelList.Parse(text);

        Assert.Null(entries);
        Assert.Equal(problem, why);
    }

    [Fact]
    public void Nothing_written_is_no_panels_and_an_ipv6_address_keeps_its_colons()
    {
        Assert.Empty(PanelList.Parse(null).Entries!);
        Assert.Equal(("fd00::5", 7700), PanelList.Parse("Lab=fd00::5").Entries!.Select(e => (e.Host, e.Port)).Single());
    }
}
