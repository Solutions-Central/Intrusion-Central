using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class DeviceStatusTests
{
    private static readonly DateTimeOffset Then = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.FromHours(-6));
    private static readonly DateTimeOffset Now = Then.AddMinutes(5);

    private static PanelDevice Keypad(int address, bool answering = true, bool tampered = false, string firmware = "1.1.22") =>
        new PanelDevice(PanelDeviceKind.Keypad, address, firmware, answering, tampered, false, answering ? 13600 : (int?)null);

    [Fact]
    public void The_first_reading_is_taken_as_it_is_with_no_time_for_how_long()
    {
        IReadOnlyList<PanelDevice> merged = DeviceStatus.Merge(null, new[] { Keypad(2), new PanelDevice(PanelDeviceKind.DoorController, 1, "1.6.3", true, false, false, null), Keypad(1) }, true, Now);

        Assert.Equal(new[] { "Keypad 1", "Keypad 2", "Door Controller 1" }, merged.Select(d => d.Name));
        Assert.All(merged, d => Assert.Null(d.LastChange));
    }

    [Fact]
    public void A_device_missing_from_a_full_reading_has_stopped_answering_and_stays_listed()
    {
        IReadOnlyList<PanelDevice> before = DeviceStatus.Merge(null, new[] { Keypad(1), Keypad(2) }, true, Then);

        IReadOnlyList<PanelDevice> after = DeviceStatus.Merge(before, new[] { Keypad(1) }, true, Now);

        PanelDevice lost = after.Single(d => d.Address == 2);
        Assert.Equal(("Not Answering", Now, "1.1.22"), (lost.StatusText, lost.LastChange, lost.Firmware));
        Assert.Null(lost.Millivolts);
        Assert.Null(after.Single(d => d.Address == 1).LastChange);

        // Said once: the next reading without it changes nothing.
        IReadOnlyList<PanelDevice> later = DeviceStatus.Merge(after, new[] { Keypad(1) }, true, Now.AddMinutes(1));
        Assert.Equal(Now, later.Single(d => d.Address == 2).LastChange);
    }

    [Fact]
    public void A_check_that_does_not_mention_a_device_leaves_it_as_it_was()
    {
        IReadOnlyList<PanelDevice> before = DeviceStatus.Merge(null, new[] { Keypad(1), Keypad(2) }, true, Then);

        IReadOnlyList<PanelDevice> after = DeviceStatus.Merge(before, new[] { Keypad(1, firmware: string.Empty) }, false, Now);

        Assert.Equal(new[] { "Normal", "Normal" }, after.Select(d => d.StatusText));
        Assert.Equal("1.1.22", after.Single(d => d.Address == 1).Firmware);
    }

    [Fact]
    public void A_change_of_status_is_dated_and_a_change_of_voltage_is_not()
    {
        IReadOnlyList<PanelDevice> before = DeviceStatus.Merge(null, new[] { Keypad(1) }, true, Then);

        IReadOnlyList<PanelDevice> tampered = DeviceStatus.Merge(before, new[] { Keypad(1, tampered: true) }, false, Now);
        IReadOnlyList<PanelDevice> lower = DeviceStatus.Merge(tampered, new[] { Keypad(1, tampered: true) with { Millivolts = 12100 } }, false, Now.AddMinutes(1));

        Assert.Equal(("Tampered", Now), (tampered[0].StatusText, tampered[0].LastChange));
        Assert.Equal((Now, 12100), (lower[0].LastChange, lower[0].Millivolts!.Value));
        Assert.Equal(StatusTone.Trouble, DeviceStatus.ToneFor(lower[0]));
        Assert.Equal(StatusTone.Normal, DeviceStatus.ToneFor(before[0]));
    }

    [Fact]
    public void A_device_number_gives_back_its_kind_and_address()
    {
        Assert.Equal((PanelDeviceKind.Keypad, 2), PanelDevice.FromNumber(Keypad(2).Number));
        Assert.Equal((PanelDeviceKind.DoorController, 31), PanelDevice.FromNumber(8031));
        Assert.Null(PanelDevice.FromNumber(7000));
        Assert.Null(PanelDevice.FromNumber(6001));
    }

    private static SiteSnapshot Site(params PanelDevice[] devices) =>
        new SiteSnapshot(new[]
        {
            new PanelState(new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01"), "Main", PanelModel.B9512G, ConnectionState.Online, Array.Empty<AreaState>(), Devices: devices),
        }, Now, false);

    [Fact]
    public void A_device_that_gets_a_problem_and_loses_it_is_a_trouble_and_a_restore()
    {
        SiteSnapshot calm = Site(Keypad(1), Keypad(2));
        SiteSnapshot lost = Site(Keypad(1), Keypad(2, answering: false));
        SiteSnapshot tampered = Site(Keypad(1), Keypad(2, tampered: true));

        PanelEvent trouble = Assert.Single(EventDeriver.Between(calm, lost, Now));
        PanelEvent other = Assert.Single(EventDeriver.Between(lost, tampered, Now));
        PanelEvent back = Assert.Single(EventDeriver.Between(tampered, calm, Now));

        Assert.Equal((PanelEventKind.DeviceTrouble, 7002, "Keypad 2 · Not Answering", "Device"), (trouble.Kind, trouble.PointNumber, trouble.PointName, trouble.NumberedAs));
        Assert.Equal((PanelEventKind.DeviceTrouble, "Keypad 2 · Tampered"), (other.Kind, other.PointName));
        Assert.Equal((PanelEventKind.DeviceRestored, "Keypad 2"), (back.Kind, back.PointName));
        Assert.Equal(EventLevel.Attention, EventCatalog.Of(PanelEventKind.DeviceTrouble).Level);
        Assert.Equal(StatusTone.Trouble, EventList.Tone(PanelEventKind.DeviceTrouble));
        Assert.True(EventList.Matches(EventTypeFilter.FaultsAndTroubles, PanelEventKind.DeviceRestored));

        // A first list of devices, or a voltage that moved, is not news.
        Assert.Empty(EventDeriver.Between(Site(), calm, Now));
        Assert.Empty(EventDeriver.Between(calm, Site(Keypad(1), Keypad(2) with { Millivolts = 12000 }), Now));
    }

    [Fact]
    public void In_the_activity_list_a_device_event_has_no_point_number_and_names_the_device()
    {
        PanelEvent e = new PanelEvent(4, Now, PanelEventKind.DeviceTrouble, Guid.NewGuid(), "Main", 0, string.Empty, 7002, "Keypad 2 · Not Answering");

        EventRow row = EventList.Build(new[] { e }, EventTypeFilter.All, null, EventRange.Last24Hours, Now).Rows.Single(r => !r.IsDay);

        Assert.Equal((string.Empty, "Keypad 2 · Not Answering", "Device Trouble"), (row.PointText, row.Name, row.Label));
        Assert.Contains(",Keypad 2 · Not Answering,", EventList.ToCsv(new[] { e }, Now.Offset));
    }

    [Fact]
    public void Devices_cross_to_the_clients_and_an_older_message_without_them_reads_as_not_known()
    {
        SiteSnapshot site = Site(Keypad(1), Keypad(2, answering: false) with { LastChange = Then }, new PanelDevice(PanelDeviceKind.PowerSupply, 1, string.Empty, true, false, true, 13100));

        SiteSnapshot back = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(7, site))).Snapshot!;

        Assert.Equal(site.Panels[0].Devices, back.Panels[0].Devices);
        Assert.Null(LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(7, Site() with { Panels = new[] { Site().Panels[0] with { Devices = null } } }))).Snapshot!.Panels[0].Devices);
    }

    [Fact]
    public void The_workspace_lists_a_panel_s_devices_under_their_own_heading_and_a_problem_needs_attention()
    {
        SiteSnapshot site = Site(Keypad(1), Keypad(2, answering: false) with { LastChange = Then });
        string id = site.Panels[0].Id.ToString("N");

        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All);

        WorkspaceRow heading = rows.Single(r => r.Kind == WorkspaceRowKind.Group);
        Assert.Equal(("Keypads and Devices", "2 Devices", "Trouble", true), (heading.Name, heading.Detail, heading.StatusText, heading.IsExpanded));
        Assert.Equal(new[] { ("Keypad 1", "Normal", ItemIcon.Keypad), ("Keypad 2", "Not Answering", ItemIcon.Keypad) },
            rows.Where(r => r.Kind == WorkspaceRowKind.Device).Select(r => (r.Name, r.StatusText, r.Icon)));
        Assert.Equal(("Trouble", "0 Areas · 0 Points · 1 Device Trouble"), (rows[0].StatusText, rows[0].Detail));

        // Only the device with a problem answers to the trouble filters.
        Assert.Equal(new[] { "Keypad 2" }, WorkspaceTree.Build(site, null, WorkspaceStatusFilter.NeedsAttention).Where(r => r.Kind == WorkspaceRowKind.Device).Select(r => r.Name));
        Assert.DoesNotContain(WorkspaceTree.Build(site, null, WorkspaceStatusFilter.Bypassed), r => r.Kind == WorkspaceRowKind.Device);

        Assert.Equal("Keypad 2\nStatus: Not Answering Since 09:00:00\nKind: Keypad\nAddress: 2\nFirmware: 1.1.22\nPanel: Main",
            Text(WorkspaceDetail.For(site, "v:" + id + ":7002", Then.AddHours(1))));
        Assert.Equal("Keypads and Devices\nKeypad 2: Not Answering\nKeypad 1: Normal\nPanel: Main", Text(WorkspaceDetail.For(site, "vg:" + id, Now)));
        Assert.Empty(WorkspaceActions.For(site, "v:" + id + ":7002"));

        // With nothing wrong, the heading stays closed and quiet.
        WorkspaceRow calm = WorkspaceTree.Build(Site(Keypad(1)), null, WorkspaceStatusFilter.All).Single(r => r.Kind == WorkspaceRowKind.Group);
        Assert.Equal(("Normal", StatusTone.Quiet, false), (calm.StatusText, calm.Tone, calm.IsExpanded));
    }

    private static string Text(DetailCard? card) =>
        card == null ? "(none)" : card.Title + string.Concat(card.Lines.Select(l => "\n" + (l.Label.Length > 0 ? l.Label + ": " : string.Empty) + l.Value));
}
