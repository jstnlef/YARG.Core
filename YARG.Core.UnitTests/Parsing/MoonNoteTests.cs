using MoonscraperChartEditor.Song;
using NUnit.Framework;

namespace YARG.Core.UnitTests.Parsing;

public class MoonNoteTests
{
    [Test]
    public void ChordTraversalStartsAtFirstMemberAndStopsAtNextTick()
    {
        var notes = new[]
        {
            new MoonNote(0, 0),
            new MoonNote(10, 1),
            new MoonNote(10, 2),
            new MoonNote(10, 3),
            new MoonNote(20, 0),
        };

        for (int i = 1; i < notes.Length; i++)
        {
            notes[i - 1].next = notes[i];
            notes[i].previous = notes[i - 1];
        }

        foreach (var start in notes)
        {
            var chord = start.chord;
            var expected = notes.Where(note => note.tick == start.tick).ToArray();
            var actual = new List<MoonNote>();
            foreach (var note in chord)
                actual.Add(note);

            Assert.That(actual, Is.EqualTo(expected));

            int count = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var note in start.chord)
                count++;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(count, Is.EqualTo(expected.Length));
            Assert.That(allocated, Is.Zero);
        }
    }
}
