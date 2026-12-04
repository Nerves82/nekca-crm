using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Tests;

public class NoteTagTests
{
    [Fact]
    public void Notes_are_tagged_newest_first_and_read_back()
    {
        var text = NoteTag.Prepend(null, new DateTime(2026, 12, 4, 9, 5, 0), "Sevren Brewer", "Called back, left a message");
        Assert.Equal("[Sevren Brewer - 12/04/26 9:05 AM {Called back, left a message}]", text);
        text = NoteTag.Prepend(text, new DateTime(2026, 12, 4, 15, 30, 0), "Pat Example", "Spoke with caller,\nall set");
        Assert.StartsWith("[Pat Example - 12/04/26 3:30 PM {Spoke with caller, all set}]\n[Sevren Brewer", text);

        var (notes, other) = NoteTag.Parse(text);
        Assert.Null(other);
        Assert.Equal(["Pat Example", "Sevren Brewer"], notes.Select(n => n.Who));
        Assert.Equal(new DateTime(2026, 12, 4, 15, 30, 0), notes[0].At);
        Assert.Equal("Called back, left a message", notes[1].Text);
    }

    [Fact]
    public void Text_typed_in_Lists_is_kept_as_the_oldest_note()
    {
        var text = NoteTag.Prepend("Left a voicemail (typed in Lists)", new DateTime(2026, 12, 4, 9, 5, 0), "Sevren Brewer", "Called again");
        var (notes, other) = NoteTag.Parse(text);
        Assert.Equal("Left a voicemail (typed in Lists)", other);
        Assert.Equal("Called again", Assert.Single(notes).Text);
    }

    [Fact]
    public void Tags_typed_by_hand_are_read_too()
    {
        var (notes, _) = NoteTag.Parse("[Sevren Brewer - 12/04/26 {Note lives here}] [Pat Example - 12/3/2026 2:15pm {Another}]");
        Assert.Equal(2, notes.Count);
        Assert.Equal(new DateTime(2026, 12, 4), notes[0].At);
        Assert.Equal(new DateTime(2026, 12, 3, 14, 15, 0), notes[1].At);
    }

    [Fact]
    public void Brackets_in_a_note_or_name_cant_break_the_tag()
    {
        var text = NoteTag.Format(new DateTime(2026, 12, 4, 9, 5, 0), "Lee [Front] - Desk", "Asked about {fuel}] and more");
        var (notes, other) = NoteTag.Parse(text);
        Assert.Null(other);
        Assert.Equal("Asked about {fuel} ] and more", Assert.Single(notes).Text);
        Assert.Equal("Lee Front – Desk", notes[0].Who);
    }
}
