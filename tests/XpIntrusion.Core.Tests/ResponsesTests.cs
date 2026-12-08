using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class ResponsesTests
{
    private static readonly Guid Panel = new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01");
    private static readonly Guid PanelCam = new Guid("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AreaCam = new Guid("22222222-2222-2222-2222-222222222222");
    private static readonly Guid PointCam = new Guid("33333333-3333-3333-3333-333333333333");
    private static readonly Guid DoorCam = new Guid("44444444-4444-4444-4444-444444444444");

    private static PanelEvent Event(PanelEventKind kind, int area = 0, int point = 0) =>
        new PanelEvent(1, DateTimeOffset.UtcNow, kind, Panel, "Panel", area, area > 0 ? "Area" : string.Empty, point, point > 0 ? "Thing" : string.Empty);

    [Fact]
    public void By_default_alarms_and_troubles_raise_alarms_and_every_change_records()
    {
        Responses r = Responses.Defaults;
        Assert.Equal(new Response(AlarmPriority.High, Responses.AlarmRecordSeconds), r.For(PanelEventKind.PointAlarm));
        Assert.Equal(new Response(AlarmPriority.Medium, Responses.ChangeRecordSeconds), r.For(PanelEventKind.PointTrouble));
        Assert.Equal(new Response(AlarmPriority.Medium, Responses.ChangeRecordSeconds), r.For(PanelEventKind.PanelOffline));
        Assert.Equal(Response.Nothing, r.For(PanelEventKind.PanelOnline));
        Assert.Equal(Response.Nothing, r.For(PanelEventKind.DeviceRestored));

        // Everything else records and raises no alarm.
        foreach (EventCatalog.Entry entry in EventCatalog.All)
        {
            Response response = r.For(entry.Kind);
            Assert.True(response.RecordSeconds > 0 || response == Response.Nothing, entry.Kind + " neither records nor is a coming-back kind.");
        }
    }

    [Fact]
    public void The_written_file_reads_back_as_it_was_written()
    {
        Responses back = Responses.Parse(Responses.Defaults.ToText(), out IReadOnlyList<string> problems);
        Assert.Empty(problems);
        foreach (EventCatalog.Entry entry in EventCatalog.All) Assert.Equal(Responses.Defaults.For(entry.Kind), back.For(entry.Kind));
    }

    [Fact]
    public void A_line_changes_only_its_kind_and_lines_not_understood_are_reported_and_left_at_default()
    {
        string text = "# a comment\r\n"
            + "PointAlarm = alarm medium, record 300\r\n"
            + "pointtrouble = alarm none\r\n"
            + "PanelOnline = record 10\r\n"
            + "NoSuchKind = alarm high\r\n"
            + "PanelOffline = alarm loud\r\n"
            + "PanelTrouble = record 99999\r\n";
        Responses r = Responses.Parse(text, out IReadOnlyList<string> problems);

        Assert.Equal(new Response(AlarmPriority.Medium, 300), r.For(PanelEventKind.PointAlarm));
        Assert.Equal(new Response(AlarmPriority.None, Responses.ChangeRecordSeconds), r.For(PanelEventKind.PointTrouble));
        Assert.Equal(new Response(AlarmPriority.None, 10), r.For(PanelEventKind.PanelOnline));
        Assert.Equal(Responses.Defaults.For(PanelEventKind.PanelOffline), r.For(PanelEventKind.PanelOffline));
        Assert.Equal(Responses.Defaults.For(PanelEventKind.PanelTrouble), r.For(PanelEventKind.PanelTrouble));
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void No_file_means_the_defaults()
    {
        Responses r = Responses.Parse(null, out IReadOnlyList<string> problems);
        Assert.Empty(problems);
        Assert.Equal(Responses.Defaults.For(PanelEventKind.PointAlarm), r.For(PanelEventKind.PointAlarm));
    }

    [Fact]
    public void Cameras_come_from_the_point_else_its_area_else_the_panel()
    {
        ThingSettings settings = ThingSettings.Empty
            .With(ThingSettings.PanelKey(Panel), new ThingSetting(new[] { PanelCam }))
            .With(ThingSettings.AreaKey(Panel, 2), new ThingSetting(new[] { AreaCam }))
            .With(ThingSettings.PointKey(Panel, 14), new ThingSetting(new[] { PointCam }))
            .With(ThingSettings.DoorKey(Panel, 1), new ThingSetting(new[] { DoorCam }));

        Assert.Equal(new[] { PointCam }, Responses.CamerasFor(settings, Event(PanelEventKind.PointAlarm, 2, 14)).ToArray());
        Assert.Equal(new[] { AreaCam }, Responses.CamerasFor(settings, Event(PanelEventKind.PointAlarm, 2, 15)).ToArray());
        Assert.Equal(new[] { PanelCam }, Responses.CamerasFor(settings, Event(PanelEventKind.PointAlarm, 3, 15)).ToArray());
        Assert.Equal(new[] { PanelCam }, Responses.CamerasFor(settings, Event(PanelEventKind.PanelOffline)).ToArray());
        Assert.Equal(new[] { DoorCam }, Responses.CamerasFor(settings, Event(PanelEventKind.DoorTrouble, 0, 1)).ToArray());
        Assert.Equal(new[] { PanelCam }, Responses.CamerasFor(settings, Event(PanelEventKind.DoorTrouble, 0, 2)).ToArray());
        Assert.Empty(Responses.CamerasFor(ThingSettings.Empty, Event(PanelEventKind.PointAlarm, 2, 14)));
    }
}
