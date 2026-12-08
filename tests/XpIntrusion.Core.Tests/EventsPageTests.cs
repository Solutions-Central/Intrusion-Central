using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Tests;

public class ListSyncTests
{
    /// <summary>A line on screen. Which object it is matters: a line that stays must be the very same one.</summary>
    private sealed class Line(string text)
    {
        public string Text { get; } = text;
    }

    private static int Sync(List<Line> list, params string[] wanted) =>
        ListSync.Apply(list, wanted, (line, text) => line.Text == text, text => new Line(text));

    private static List<Line> Lines(params string[] texts) => texts.Select(t => new Line(t)).ToList();

    [Fact]
    public void A_list_that_already_shows_it_is_not_touched()
    {
        List<Line> list = Lines("c", "b", "a");
        Line[] before = list.ToArray();

        Assert.Equal(0, Sync(list, "c", "b", "a"));

        Assert.Equal(before, list);
    }

    [Fact]
    public void A_new_event_goes_in_at_the_top_and_every_other_line_stays_the_same_line()
    {
        List<Line> list = Lines("c", "b", "a");
        Line[] before = list.ToArray();

        Assert.Equal(1, Sync(list, "d", "c", "b", "a"));

        Assert.Equal(new[] { "d", "c", "b", "a" }, list.Select(l => l.Text));
        Assert.Same(before[0], list[1]);
        Assert.Same(before[1], list[2]);
        Assert.Same(before[2], list[3]);
    }

    [Fact]
    public void When_the_list_is_full_the_new_one_goes_in_and_the_oldest_falls_off()
    {
        List<Line> list = Lines("c", "b", "a");
        Line[] before = list.ToArray();

        Assert.Equal(2, Sync(list, "d", "c", "b"));

        Assert.Equal(new[] { "d", "c", "b" }, list.Select(l => l.Text));
        Assert.Same(before[0], list[1]);
        Assert.Same(before[1], list[2]);
    }

    [Fact]
    public void Lines_that_no_longer_belong_are_taken_out_from_anywhere()
    {
        List<Line> list = Lines("e", "d", "c", "b", "a");
        Line[] before = list.ToArray();

        Assert.Equal(3, Sync(list, "d", "b"));

        Assert.Equal(new[] { "d", "b" }, list.Select(l => l.Text));
        Assert.Same(before[1], list[0]);
        Assert.Same(before[3], list[1]);
    }

    [Fact]
    public void A_wholly_different_list_replaces_what_was_there()
    {
        List<Line> list = Lines("c", "b", "a");

        Sync(list, "z", "y");

        Assert.Equal(new[] { "z", "y" }, list.Select(l => l.Text));
    }

    [Fact]
    public void An_empty_list_is_filled_and_a_full_one_is_emptied()
    {
        var list = new List<Line>();
        Assert.Equal(2, Sync(list, "b", "a"));
        Assert.Equal(new[] { "b", "a" }, list.Select(l => l.Text));

        Assert.Equal(2, Sync(list));
        Assert.Empty(list);
    }

    [Fact]
    public void Lines_that_changed_places_end_up_in_the_wanted_order()
    {
        List<Line> list = Lines("b", "c", "a");

        Sync(list, "a", "b", "c");

        Assert.Equal(new[] { "a", "b", "c" }, list.Select(l => l.Text));
    }
}

public class EventsPageLayoutTests
{
    [Fact]
    public void It_starts_at_the_designed_widths()
    {
        var layout = new EventsPageLayout();

        Assert.Equal(120, layout[EventsColumn.Time]);
        Assert.Equal(130, layout[EventsColumn.Event]);
        Assert.Equal(60, layout[EventsColumn.Point]);
        Assert.Equal(190, layout[EventsColumn.Area]);
        Assert.Equal(170, layout[EventsColumn.Panel]);
        Assert.Equal(260, layout[EventsColumn.Name]);
    }

    [Fact]
    public void A_width_is_kept_within_its_limits_and_says_whether_it_changed()
    {
        var layout = new EventsPageLayout();

        Assert.True(layout.Set(EventsColumn.Time, 200.4));
        Assert.Equal(200, layout[EventsColumn.Time]);
        Assert.False(layout.Set(EventsColumn.Time, 200));

        layout.Set(EventsColumn.Time, 3);
        Assert.Equal(44, layout[EventsColumn.Time]);
        layout.Set(EventsColumn.Time, 5000);
        Assert.Equal(600, layout[EventsColumn.Time]);

        // Name, which the divider beside the recording widens, goes further either way than the others.
        layout.Set(EventsColumn.Name, 10);
        Assert.Equal(80, layout[EventsColumn.Name]);
        layout.Set(EventsColumn.Name, 5000);
        Assert.Equal(1600, layout[EventsColumn.Name]);

        Assert.False(layout.Set(EventsColumn.Area, double.NaN));
        Assert.False(layout.Set(EventsColumn.Area, double.PositiveInfinity));
        Assert.Equal(190, layout[EventsColumn.Area]);
    }

    [Fact]
    public void What_is_written_is_read_back_the_same()
    {
        var saved = new EventsPageLayout();
        saved.Set(EventsColumn.Time, 96);
        saved.Set(EventsColumn.Area, 240);
        saved.Set(EventsColumn.Name, 760);

        string text = saved.ToText();
        Assert.Equal("Time=96; Event=130; Point=60; Name=760; Area=240; Panel=170", text);

        var read = new EventsPageLayout();
        read.Apply(text);
        Assert.Equal(text, read.ToText());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    [InlineData("Time=wide; Colour=12; =40; 5=90; Recording")]
    public void Text_that_cannot_be_read_leaves_the_widths_as_they_were(string? text)
    {
        var layout = new EventsPageLayout();
        string before = layout.ToText();

        layout.Apply(text);

        Assert.Equal(before, layout.ToText());
    }

    [Fact]
    public void A_damaged_part_is_passed_over_and_the_rest_is_taken_within_limits()
    {
        var layout = new EventsPageLayout();

        layout.Apply("time = 100 ;Event=abc;AREA=2;Name=99999");

        Assert.Equal(100, layout[EventsColumn.Time]);
        Assert.Equal(130, layout[EventsColumn.Event]);
        Assert.Equal(44, layout[EventsColumn.Area]);
        Assert.Equal(1600, layout[EventsColumn.Name]);
    }

    [Fact]
    public void A_width_saved_for_the_recording_before_the_list_set_its_own_width_is_passed_over()
    {
        var layout = new EventsPageLayout();
        string before = layout.ToText();

        // The recording now takes whatever the list leaves; its old saved width means nothing any more.
        layout.Apply("Recording=1100");

        Assert.Equal(before, layout.ToText());
    }
}

public class ColumnLayoutTests
{
    private static ColumnLayout Workspace() => new(
        new ColumnLayout.Column("Point", 64, 44, 200),
        new ColumnLayout.Column("Status", 150, 90, 320));

    [Fact]
    public void Each_column_keeps_to_its_own_limits()
    {
        ColumnLayout layout = Workspace();

        layout.Set("Point", 1000);
        layout.Set("Status", 1);

        Assert.Equal(200, layout["Point"]);
        Assert.Equal(90, layout["Status"]);
        Assert.Equal(64, layout.Default("Point"));
        Assert.Equal("Point=200; Status=90", layout.ToText());
    }

    [Fact]
    public void A_column_it_does_not_have_is_passed_over()
    {
        ColumnLayout layout = Workspace();

        Assert.False(layout.Set("Area", 120));
        layout.Apply("Area=120; status=200");

        Assert.Equal("Point=64; Status=200", layout.ToText());
    }

    [Fact]
    public void A_column_that_could_not_be_saved_and_read_back_is_refused_when_it_is_made()
    {
        Assert.Throws<ArgumentException>(() => new ColumnLayout.Column("Last;Change", 130, 80, 320));
        Assert.Throws<ArgumentException>(() => new ColumnLayout.Column("Status", 50, 90, 320));
        Assert.Throws<ArgumentException>(() => new ColumnLayout());
    }
}

public sealed class LayoutFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "xpintrusion-layout-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "nested", "layout.txt");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Nothing_saved_reads_as_nothing()
    {
        Assert.Null(new LayoutFile(FilePath).Read("Events"));
    }

    [Fact]
    public void What_is_saved_for_a_page_is_read_back_by_a_later_session()
    {
        new LayoutFile(FilePath).Write("Events", "Time=96; Recording=760");

        Assert.Equal("Time=96; Recording=760", new LayoutFile(FilePath).Read("Events"));
    }

    [Fact]
    public void Saving_one_page_leaves_the_others_as_they_were()
    {
        var file = new LayoutFile(FilePath);
        file.Write("Events", "Time=96");
        file.Write("Workspace", "Name=300");
        file.Write("Events", "Time=110");

        Assert.Equal("Time=110", file.Read("Events"));
        Assert.Equal("Name=300", file.Read("Workspace"));
        Assert.Equal(new[] { "Events: Time=110", "Workspace: Name=300" }, File.ReadAllLines(FilePath));
        Assert.False(File.Exists(FilePath + ".new"));
    }

    [Fact]
    public void Lines_that_are_not_an_arrangement_are_passed_over()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllLines(FilePath, new[] { "", "no colon here", ": no name", "Events: Time=96" });

        Assert.Equal("Time=96", new LayoutFile(FilePath).Read("Events"));
        Assert.Null(new LayoutFile(FilePath).Read("no colon here"));
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_said_once_and_does_not_stop_anything()
    {
        // A folder stands where the file should be, so it can be neither read as a file nor replaced.
        Directory.CreateDirectory(FilePath);
        var said = new List<string>();
        var file = new LayoutFile(FilePath, said.Add);

        file.Write("Events", "Time=96");

        Assert.Single(said);
        Assert.StartsWith("The page arrangement could not be saved", said[0]);
        Assert.Null(file.Read("Events"));
    }

    [Fact]
    public void A_page_name_that_would_break_the_file_is_refused()
    {
        var file = new LayoutFile(FilePath);

        Assert.Throws<ArgumentException>(() => file.Write("Events: Extra", "Time=96"));
        Assert.Throws<ArgumentException>(() => file.Write(" ", "Time=96"));
    }
}
