using XpIntrusion.Core.Recording;

namespace XpIntrusion.Core.Tests;

/// <summary>Export Clip beside a recording: how long, what it is called, where it goes, and what the page says on the way.</summary>
public class ClipExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 14, 30, 0, TimeSpan.FromHours(-5));
    private static readonly string Folder = Path.Combine("C:", "Exports");

    [Fact]
    public void A_clip_takes_in_the_length_chosen_each_side_of_the_moment_and_never_runs_past_now()
    {
        DateTimeOffset at = Now.AddHours(-1);
        Assert.Equal(new[] { "30 Seconds Each Side", "2 Minutes Each Side", "10 Minutes Each Side" }, ClipChoices.Lengths.Select(l => l.Name));

        var window = ClipChoices.Window(at, ClipChoices.Lengths[1], Now);
        Assert.Equal((at.AddMinutes(-2), at.AddMinutes(2)), (window.Key, window.Value));

        // Ten seconds ago: what has not happened yet has not been recorded.
        var recent = ClipChoices.Window(Now.AddSeconds(-10), ClipChoices.Lengths[0], Now);
        Assert.Equal((Now.AddSeconds(-40), Now), (recent.Key, recent.Value));
    }

    [Fact]
    public void The_window_and_the_cameras_are_said_in_plain_words()
    {
        DateTimeOffset at = new(2026, 11, 19, 14, 14, 7, TimeSpan.FromHours(-5));
        Assert.Equal("2:13:37 PM to 2:14:37 PM", ClipChoices.WindowText(at.AddSeconds(-30), at.AddSeconds(30), Now));
        Assert.Equal("Nov 18 · 2:13:37 PM to 2:14:37 PM", ClipChoices.WindowText(at.AddDays(-1).AddSeconds(-30), at.AddDays(-1).AddSeconds(30), Now));
        Assert.Equal("Nov 18 · 11:59:00 PM to Nov 19 · 12:01:00 AM",
            ClipChoices.WindowText(new DateTimeOffset(2026, 11, 18, 23, 59, 0, Now.Offset), new DateTimeOffset(2026, 11, 19, 0, 1, 0, Now.Offset), Now));

        Assert.Equal("Dock Camera", ClipChoices.CamerasText(new[] { "Dock Camera" }));
        Assert.Equal("Dock Camera and Yard", ClipChoices.CamerasText(new[] { "Dock Camera", "Yard" }));
        Assert.Equal("A, B and C", ClipChoices.CamerasText(new[] { "A", "B", "C" }));
        Assert.Equal(string.Empty, ClipChoices.CamerasText(Array.Empty<string>()));

        Assert.Equal("Save As", ClipChoices.GoLabel(ClipFormat.Video));
        Assert.Equal("Add to Export List", ClipChoices.GoLabel(ClipFormat.ExportList));
        Assert.Equal(3, ClipChoices.FormatNames.Count);
        Assert.All(Enum.GetValues<ClipFormat>(), f => Assert.False(string.IsNullOrWhiteSpace(ClipChoices.FormatHelp(f))));
    }

    [Fact]
    public void The_name_offered_says_what_and_when_and_is_safe_to_be_a_file_name()
    {
        Assert.Equal("Loading Dock Door 2026-11-13 02-14-07", ClipNaming.Suggest("Loading Dock Door", new DateTimeOffset(2026, 11, 13, 2, 14, 7, TimeSpan.Zero)));
        Assert.Equal("Recording 2026-11-13 02-14-07", ClipNaming.Suggest("  ", new DateTimeOffset(2026, 11, 13, 2, 14, 7, TimeSpan.Zero)));

        Assert.Equal("Door A B", ClipNaming.Clean("Door: A/B?"));
        Assert.Equal("Gate", ClipNaming.Clean("Gate.. "));
        Assert.Equal("con Clip", ClipNaming.Clean("con"));
        Assert.Equal(80, ClipNaming.Clean(new string('x', 200)).Length);
        Assert.Equal(string.Empty, ClipNaming.Clean(null));
        Assert.Equal(".mkv", ClipNaming.Extension(ClipFormat.Video));
        Assert.Equal(string.Empty, ClipNaming.Extension(ClipFormat.XProtect));
    }

    [Fact]
    public void One_camera_is_saved_as_the_file_chosen_and_several_as_one_file_each_beside_it()
    {
        string chosen = Path.Combine(Folder, "Dock.mkv");
        ClipPlan one = ClipNaming.Plan(ClipFormat.Video, chosen, new[] { "Dock Camera" }, _ => true);
        Assert.Equal(new[] { chosen }, one.Files);

        // The file chosen is the operator's to write over; the others are never written over.
        var taken = new HashSet<string> { Path.Combine(Folder, "Dock - Dock Camera.mkv") };
        ClipPlan two = ClipNaming.Plan(ClipFormat.Video, chosen, new[] { "Dock Camera", "Yard: West" }, taken.Contains);
        Assert.Equal(new[] { Path.Combine(Folder, "Dock - Dock Camera (2).mkv"), Path.Combine(Folder, "Dock - Yard West.mkv") }, two.Files);
        Assert.Equal(two.Files[0], two.Shown);

        // Two cameras of the same name still get two files.
        ClipPlan same = ClipNaming.Plan(ClipFormat.Video, Path.Combine(Folder, "Dock"), new[] { "Cam", "Cam" }, _ => false);
        Assert.Equal(new[] { Path.Combine(Folder, "Dock - Cam.mkv"), Path.Combine(Folder, "Dock - Cam (2).mkv") }, same.Files);
    }

    [Fact]
    public void XProtects_format_is_one_new_folder_that_never_takes_the_place_of_one_already_there()
    {
        var taken = new HashSet<string> { Path.Combine(Folder, "Dock") };
        ClipPlan plan = ClipNaming.Plan(ClipFormat.XProtect, Path.Combine(Folder, "Dock.mkv"), new[] { "A", "B" }, taken.Contains);
        Assert.Equal(new[] { Path.Combine(Folder, "Dock (2)") }, plan.Files);

        Assert.Throws<ArgumentException>(() => ClipNaming.Plan(ClipFormat.ExportList, Path.Combine(Folder, "Dock"), new[] { "A" }, _ => false));
        Assert.Throws<ArgumentException>(() => ClipNaming.Plan(ClipFormat.Video, " ", new[] { "A" }, _ => false));
    }

    [Fact]
    public void Saving_a_clip_goes_from_choosing_to_saving_to_saved_and_says_so_at_each_step()
    {
        var flow = new ClipExportFlow();
        Assert.Equal((ClipExportState.Idle, string.Empty), (flow.State, flow.StatusText));

        flow.Choose();
        Assert.Equal(ClipExportState.Choosing, flow.State);
        flow.Choose();
        Assert.Equal(ClipExportState.Idle, flow.State);

        flow.Choose();
        flow.Started("Loading Dock Door", Path.Combine(Folder, "Dock.mkv"), Now);
        Assert.True(flow.IsBusy);
        Assert.False(flow.Progressed(42, null, Now.AddSeconds(5)));
        Assert.Equal("Saving Loading Dock Door · 42%", flow.StatusText);

        // Pressing Export Clip again while it saves does nothing.
        flow.Choose();
        Assert.Equal(ClipExportState.Exporting, flow.State);

        Assert.False(flow.Progressed(100, string.Empty, Now.AddSeconds(9)));
        flow.SavedTo(Path.Combine(Folder, "Dock.mkv.mkv"));
        Assert.Equal((ClipExportState.Done, "Saved to " + Path.Combine(Folder, "Dock.mkv.mkv")), (flow.State, flow.StatusText));
        Assert.True(flow.IsOver);

        flow.Close();
        Assert.Equal(ClipExportState.Idle, flow.State);
    }

    [Fact]
    public void A_clip_of_several_cameras_says_how_many_files_and_where()
    {
        var flow = new ClipExportFlow();
        flow.Started("Dock", Path.Combine(Folder, "Dock - A.mkv"), Now, 2);
        flow.Progressed(100, null, Now);

        Assert.Equal("Saved 2 files to " + Folder, flow.StatusText);
    }

    [Fact]
    public void A_failure_is_one_plain_sentence_and_a_stop_ends_as_cancelled()
    {
        var failed = new ClipExportFlow();
        failed.Started("Dock", "x.mkv", Now);
        failed.Progressed(10, "The recording server did not answer\r\nCode 17", Now);
        Assert.Equal("The clip was not saved. The recording server did not answer Code 17.", failed.StatusText);
        Assert.Equal(ClipExportState.Failed, failed.State);

        var empty = new ClipExportFlow();
        empty.Failed("  ");
        Assert.Equal("The clip was not saved. XProtect did not say why.", empty.StatusText);

        var stopped = new ClipExportFlow();
        stopped.Started("Dock", "x.mkv", Now);
        stopped.CancelAsked();
        Assert.Equal(("Stopping", true), (stopped.StatusText, stopped.IsBusy));
        stopped.Stopped();
        Assert.Equal((ClipExportState.Cancelled, "Cancelled. Nothing was saved."), (stopped.State, stopped.StatusText));

        // Progress that comes in after the stop is not taken.
        Assert.False(stopped.Progressed(100, null, Now));
        Assert.Equal(ClipExportState.Cancelled, stopped.State);
    }

    [Fact]
    public void An_export_that_stands_still_too_long_is_given_up_on_and_the_page_is_never_left_waiting()
    {
        var flow = new ClipExportFlow();
        flow.Started("Dock", "x.mkv", Now);
        flow.Progressed(30, null, Now.AddSeconds(1));

        Assert.False(flow.Progressed(30, null, Now.AddSeconds(1) + ClipExportFlow.GivesUpAfter));
        Assert.True(flow.Progressed(30, null, Now.AddSeconds(2) + ClipExportFlow.GivesUpAfter));
        Assert.Equal("The clip was not saved. XProtect stopped sending the recording.", flow.StatusText);

        // Progress that moves keeps it going, however long it takes in all.
        var slow = new ClipExportFlow();
        slow.Started("Dock", "x.mkv", Now);
        for (int minute = 1; minute <= 10; minute++) Assert.False(slow.Progressed(minute * 9, null, Now.AddMinutes(minute)));
        Assert.Equal(ClipExportState.Exporting, slow.State);
        Assert.Equal(90, slow.Percent);
        Assert.False(slow.Progressed(250, null, Now.AddMinutes(11)));
        Assert.Equal(ClipExportState.Done, slow.State);
    }

    [Fact]
    public void Putting_it_on_XProtects_export_list_says_where_to_finish_it()
    {
        var flow = new ClipExportFlow();
        flow.Choose();
        flow.Added();

        Assert.Equal((ClipExportState.Added, "Added to XProtect's export list. Finish it on the Exports tab."), (flow.State, flow.StatusText));
    }
}
