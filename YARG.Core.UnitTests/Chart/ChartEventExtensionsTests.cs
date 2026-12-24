using NUnit.Framework;
using YARG.Core.Chart;

namespace YARG.Core.UnitTests.Chart;

public class ChartEventExtensionsTests
{
    [Test]
    public void TimeLookupsUseDoubleOrderingAndReturnTheFirstExactMatch()
    {
        var events = new List<TempoChange>();
        Check(0, -1);

        events.Add(new TempoChange(120, -1, 0));
        events.Add(new TempoChange(120, -0.0, 1));
        events.Add(new TempoChange(120, 0.0, 2));
        events.Add(new TempoChange(120, 0.5, 3));
        events.Add(new TempoChange(120, 0.5, 4));

        Check(double.NaN, -1);
        Check(double.NegativeInfinity, -1);
        Check(-1, 0);
        Check(-0.25, 0);
        Check(0, 1);
        Check(double.Epsilon, 2);
        Check(0.5, 3);
        Check(double.PositiveInfinity, 4);

        // Double.CompareTo sorts NaN before all numeric values.
        events.Insert(0, new TempoChange(120, double.NaN, 0));
        Check(double.NaN, 0);
        Check(double.NegativeInfinity, 0);

        void Check(double time, int index)
        {
            var expected = index < 0 ? null : events[index];
            Assert.That(events.LowerBound(time), Is.EqualTo(index));
            Assert.That(events.LowerBoundElement(time), Is.SameAs(expected));
            Assert.That(events.LowerBoundElement(time, out var actual), Is.EqualTo(index >= 0));
            Assert.That(actual, Is.SameAs(expected));
        }
    }

    [Test]
    public void TickLookupsMatchLinearSearchWithDuplicateEvents()
    {
        var random = new Random(535);
        var events = new List<TempoChange>();
        uint lastTick = 0;
        for (int count = 0; count <= 64; count++)
        {
            Check(0);
            Check(uint.MaxValue);
            for (uint tick = 1; tick <= lastTick + 1; tick++)
            {
                Check(tick);
            }

            lastTick += (uint) random.Next(4);
            events.Add(new TempoChange(120, count, lastTick));
        }

        void Check(uint tick)
        {
            int index = events.FindIndex(e => e.Tick == tick);
            if (index < 0)
            {
                index = events.FindLastIndex(e => e.Tick < tick);
            }

            var expected = index < 0 ? null : events[index];
            Assert.That(events.LowerBound(tick), Is.EqualTo(index));
            Assert.That(events.LowerBoundElement(tick), Is.SameAs(expected));
            Assert.That(events.LowerBoundElement(tick, out var actual), Is.EqualTo(index >= 0));
            Assert.That(actual, Is.SameAs(expected));
        }
    }
}
