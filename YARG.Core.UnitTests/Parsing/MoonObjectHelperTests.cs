using MoonscraperChartEditor.Song;
using NUnit.Framework;

namespace YARG.Core.UnitTests.Parsing;

public class MoonObjectHelperTests
{
    [Test]
    public void GetRangeMatchesInclusiveTickFilter()
    {
        uint[] ticks = { 0, 1, 9, 10, 11, 19, 20, 21, uint.MaxValue - 1, uint.MaxValue };
        var notes = new List<MoonNote>();
        CheckRanges();
        foreach (uint tick in new uint[] { 0, 10, 10, 10, 20, 20, uint.MaxValue, uint.MaxValue })
        {
            notes.Add(new MoonNote(tick, notes.Count));
            CheckRanges();
        }

        void CheckRanges()
        {
            foreach (uint start in ticks)
            {
                foreach (uint end in ticks)
                {
                    var expected = notes.Where(note => note.tick >= start && note.tick <= end).ToList();
                    MoonObjectHelper.GetRange(notes, start, end, out int index, out int length);

                    int first = expected.Count == 0 ? 0 : notes.IndexOf(expected[0]);
                    Assert.That((index, length), Is.EqualTo((first, expected.Count)),
                        $"Range [{start}, {end}] with {notes.Count} notes");
                }
            }
        }
    }
}
