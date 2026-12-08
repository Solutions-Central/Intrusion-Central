using System;
using System.Collections.Generic;
using XpIntrusion.Core.Access;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class SourceCamerasTextTests
{
    private static readonly Guid Publisher = new("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");
    private static readonly Guid UnitA = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid UnitB = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid CamA = new("e4b37b36-fff6-49d6-b8b1-4fca99a9c85e");
    private static readonly Guid CamB = new("a0c155d8-0c5e-4d77-8231-01ecfde34828");

    private static AccessIntegration Integration(Dictionary<string, IReadOnlyList<Guid>> cameras, Dictionary<string, Guid> units) =>
        new(Guid.NewGuid(), "Panel", Array.Empty<Guid>(), cameras, units);

    [Fact]
    public void Each_unit_gets_its_associated_cameras_by_XProtect_id()
    {
        var integration = Integration(
            new Dictionary<string, IReadOnlyList<Guid>> { ["a:p:1:11"] = new[] { CamA, CamB }, ["a:p:2"] = new[] { CamB } },
            new Dictionary<string, Guid> { ["a:p:1:11"] = UnitA, ["a:p:2"] = UnitB });

        string text = SourceCamerasText.Write(Publisher, new[] { integration });

        Assert.Equal("v1\n" + Publisher + "\n" + UnitA + "|" + CamA + "," + CamB + "\n" + UnitB + "|" + CamB + "\n", text);
    }

    [Fact]
    public void Units_XProtect_has_no_id_for_or_without_cameras_are_left_out()
    {
        var integration = Integration(
            new Dictionary<string, IReadOnlyList<Guid>> { ["a:p:1:11"] = new[] { CamA }, ["a:p:9"] = new[] { CamB }, ["a:p:2"] = Array.Empty<Guid>() },
            new Dictionary<string, Guid> { ["a:p:1:11"] = UnitA, ["a:p:2"] = UnitB });

        Assert.Equal("v1\n" + Publisher + "\n" + UnitA + "|" + CamA + "\n", SourceCamerasText.Write(Publisher, new[] { integration }));
    }

    [Fact]
    public void Nothing_read_yet_is_an_empty_list() =>
        Assert.Equal("v1\n" + Publisher + "\n", SourceCamerasText.Write(Publisher, Array.Empty<AccessIntegration>()));
}
