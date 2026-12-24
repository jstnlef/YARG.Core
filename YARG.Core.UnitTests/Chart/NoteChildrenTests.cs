using NUnit.Framework;
using YARG.Core.Chart;

namespace YARG.Core.UnitTests.Chart;

public class NoteChildrenTests
{
    private static DrumNote CreateNote(int pad) => new(pad, DrumNoteType.Neutral, 0, 0, 0, 0);

    [Test]
    public void EarlierChordChildCanSustainPastTheLastNote()
    {
        var chord = new GuitarNote(FiveFretGuitarFret.Green, GuitarNoteType.Strum, 0, 0, 1, 0, 100, 0);
        chord.AddChildNote(new GuitarNote(FiveFretGuitarFret.Red, GuitarNoteType.Strum, 0, 0, 1, 3, 100, 300));
        var last = new GuitarNote(FiveFretGuitarFret.Yellow, GuitarNoteType.Strum, 0, 0, 2, 0, 200, 0);

        var notes = new List<GuitarNote> { chord, last };
        Assert.That(notes.GetNoteEndTime(), Is.EqualTo(4));
    }

    [Test]
    public void SingleNoteTraversalAndStateChangesDoNotAllocate()
    {
        static int Visit(DrumNote note)
        {
            int count = note.ChildNotes.Count;
            foreach (var child in note.ChildNotes)
                count++;
            foreach (var gem in note.AllNotes)
                count++;
            note.SetHitState(true, true);
            note.SetMissState(false, true);
            note.ResetNoteState();
            return count;
        }

        Visit(CreateNote(1));
        var note = CreateNote(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = Visit(note);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(count, Is.EqualTo(1));
        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void RemovingTheLastChildRestoresASingleNote()
    {
        var parent = CreateNote(1);
        var children = parent.ChildNotes;
        Assert.That(parent.IsChord, Is.False);

        var child = CreateNote(2);
        parent.AddChildNote(child);
        Assert.That(parent.IsChord, Is.True);

        parent.RemoveChildNote(child);
        Assert.That(children.Count, Is.Zero);
        Assert.That(parent.IsChord, Is.False);
    }

    [Test]
    public void ChildrenReflectMutationsAndAreIndependentAcrossClones()
    {
        var parent = CreateNote(1);
        var children = parent.ChildNotes;
        var child = CreateNote(2);
        parent.AddChildNote(child);

        Assert.That(children.Count, Is.EqualTo(1));
        Assert.That(child.Parent, Is.SameAs(parent));
        var clone = parent.Clone();
        Assert.That(clone.ChildNotes[0].Parent, Is.SameAs(clone));

        Assert.That(clone.ChildNotes[0], Is.Not.SameAs(child));
        Assert.That(children[0], Is.SameAs(child));
        Assert.That(children.Single(), Is.SameAs(child));

        parent.AddChildNote(CreateNote(3));
        Assert.That(children.Count, Is.EqualTo(2));
        Assert.That(clone.ChildNotes.Count, Is.EqualTo(1));
    }
}
