using NUnit.Framework;
using YARG.Core.Engine.Guitar;
using YARG.Core.Game;
using YARG.Core.Input;
using YARG.Core.IO;
using YARG.Core.Replays;

namespace YARG.Core.UnitTests.Replays;

public class ReplayCalibrationTests
{
    private static ReplayFrame Frame(long offset) => new(
        new YargProfile { CurrentInstrument = Instrument.FiveFretGuitar, InputCalibrationMilliseconds = offset },
        EnginePreset.Default.FiveFretGuitar.Create([], [], false), new GuitarStats(),
        [GameInput.Create(.975, GuitarAction.Fret1, true)]);

    [Test]
    public void EachPlayerRetainsSignedCalibrationAndOriginalInputTime()
    {
        long[] offsets = [25, -37, 0];
        var data = new ReplayData(new(), new(), new(), true, offsets.Select(Frame).ToArray(), []);
        var bytes = data.Serialize();
        using var buffer = FixedArray<byte>.Alloc(bytes.Length);
        bytes.CopyTo(buffer.Span);
        var decoded = new ReplayData(buffer.ToValueStream(), ReplayIO.REPLAY_VERSIONS.CURRENT, default);
        Assert.That(decoded.Frames.Select(f => f.Profile.InputCalibrationMilliseconds), Is.EqualTo(offsets));
        foreach (var frame in decoded.Frames)
            Assert.That(frame.Inputs.Single().Time, Is.EqualTo(.975));
    }

    [Test]
    public void Version21ReadsTheInputCountImmediatelyAfterStats()
    {
        var frame = Frame(25);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("RPFM"u8);
        frame.Profile.Serialize(writer);
        frame.EngineParameters.Serialize(writer);
        frame.Stats.Serialize(writer);
        writer.Write(1);
        writer.Write(.975);
        writer.Write((int) GuitarAction.Fret1);
        writer.Write(1);
        using var buffer = FixedArray<byte>.Alloc((int)bytes.Length);
        bytes.ToArray().CopyTo(buffer.Span);
        var stream = buffer.ToValueStream();
        var decoded = new ReplayFrame(ref stream, 21);
        Assert.That(decoded.Profile.InputCalibrationMilliseconds, Is.Zero);
        Assert.That(decoded.Inputs.Single().Time, Is.EqualTo(.975));
        Assert.That(stream.Position, Is.EqualTo(bytes.Length));
    }
}
