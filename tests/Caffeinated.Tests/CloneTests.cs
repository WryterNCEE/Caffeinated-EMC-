using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

public class CloneTests
{
    [Fact]
    public void Json_round_trip_deep_clones_a_template_with_no_shared_references()
    {
        var original = new TestTemplate
        {
            Name = "orig",
            TargetValue = 10,
            Segments =
            {
                new BandSegment { Name = "seg", StartHz = 80e6, StopHz = 1e9, CalTableName = "V" }
            },
            MonitorChannels = { new MonitorChannelConfig { Name = "ping", Target = "10.0.0.1" } },
            Positions = { "Face 1 / V", "Face 1 / H" }
        };

        var clone = JsonStore.Deserialize<TestTemplate>(JsonStore.Serialize(original));

        // equal by value…
        Assert.Equal(original.Name, clone.Name);
        Assert.Equal(original.Segments.Count, clone.Segments.Count);
        Assert.Equal(original.MonitorChannels[0].Target, clone.MonitorChannels[0].Target);

        // …but fully independent: a change to the nested objects of the clone must not change the original
        var originalPositionCount = original.Positions.Count;
        clone.Segments[0].CalTableName = "H";
        clone.MonitorChannels[0].Target = "changed";
        clone.Positions.Add("Face 2 / V");

        Assert.Equal("V", original.Segments[0].CalTableName);
        Assert.Equal("10.0.0.1", original.MonitorChannels[0].Target);
        Assert.Equal(originalPositionCount, original.Positions.Count); // the Add of the clone did not go into the original
        Assert.Equal(originalPositionCount + 1, clone.Positions.Count);
    }
}
