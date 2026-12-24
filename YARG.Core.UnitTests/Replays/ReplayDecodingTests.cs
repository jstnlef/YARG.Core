using System.Buffers.Binary;
using NUnit.Framework;
using YARG.Core.Engine.Guitar;
using YARG.Core.Game;
using YARG.Core.Input;
using YARG.Core.IO;
using YARG.Core.Replays;

namespace YARG.Core.UnitTests.Replays;

public class ReplayDecodingTests
{
    [Test]
    public void StringCannotReadPastItsSlice()
    {
        using var buffer = FixedArray<byte>.Alloc(3);
        new byte[] { 2, 65, 66 }.CopyTo(buffer.Span);
        var stream = buffer.ToValueStream().Slice(2);
        Assert.Throws<InvalidDataException>(() => stream.ReadString());
        Assert.That(stream.Position, Is.EqualTo(1));
    }

    [Test]
    public void SliceLengthCannotWrapPastEnd()
    {
        using var buffer = FixedArray<byte>.Alloc(2);
        var stream = buffer.ToValueStream();
        stream.ReadByte();
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Slice(int.MaxValue));
        Assert.That(stream.Position, Is.EqualTo(1));
    }

    private static ReplayData Decode(byte[] bytes, ReplayReadOptions options = default)
    {
        using var buffer = FixedArray<byte>.Alloc(bytes.Length);
        bytes.CopyTo(buffer.Span);
        return new ReplayData(buffer.ToValueStream(), ReplayIO.REPLAY_VERSIONS.CURRENT, options);
    }

    [Test]
    public void RejectsNegativePresetCount()
    {
        var bytes = new ReplayData(new(), new(), new(), false, [], []).Serialize().ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(sizeof(int)), -1);
        Assert.Throws<InvalidDataException>(() => Decode(bytes));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RejectsTruncatedFrameTimesEvenWhenDiscarded(bool keep)
    {
        var bytes = new ReplayData(new(), new(), new(), false, [], [0.5]).Serialize().ToArray();
        Assert.Throws<InvalidDataException>(() => Decode(bytes[..^1], new ReplayReadOptions { KeepFrameTimes = keep }));
    }

    [Test]
    public void RejectsNegativeBufferLength()
    {
        using var source = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => FixedArray.Read(source, -1));
    }

    [Test]
    public void FileAndHeaderLimitsApplyToCombinedAndSplitReads()
    {
        string path = VocalReplayCodecCompatibilityTests.FixturePath("v19-free.replay");
        var bytes = File.ReadAllBytes(path);
        var limits = new ReplayReadLimits
        {
            MaxFileBytes = bytes.Length,
            MaxHeaderBytes = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(28)),
        };
        var options = new ReplayReadOptions { Limits = limits };
        var (result, info) = ReplayIO.TryReadMetadata(path, options);
        Assert.That(result, Is.EqualTo(ReplayReadResult.Valid));
        Assert.That(ReplayIO.TryLoadData(info, options).Result, Is.EqualTo(ReplayReadResult.Valid));
        Assert.That(ReplayIO.TryDeserialize(path, options).Result, Is.EqualTo(ReplayReadResult.Valid));

        void Reject()
        {
            Assert.That(ReplayIO.TryReadMetadata(path, options).Result, Is.EqualTo(ReplayReadResult.Corrupted));
            Assert.That(ReplayIO.TryLoadData(info, options).Result, Is.EqualTo(ReplayReadResult.Corrupted));
            Assert.That(ReplayIO.TryDeserialize(path, options).Result, Is.EqualTo(ReplayReadResult.Corrupted));
        }

        limits.MaxFileBytes--;
        Reject();
        limits.MaxFileBytes++;
        limits.MaxHeaderBytes--;
        Reject();
    }

    [Test]
    public void MetadataHonorsPlayerStringAndVersionLimits()
    {
        string path = VocalReplayCodecCompatibilityTests.FixturePath("v19-free.replay");
        var options = new ReplayReadOptions { RequireCurrentVersions = true };
        Assert.That(ReplayIO.TryDeserialize(path, options).Result, Is.EqualTo(ReplayReadResult.InvalidVersion));
        options = new ReplayReadOptions { Limits = new ReplayReadLimits { MaxPlayers = 0 } };
        Assert.That(ReplayIO.TryReadMetadata(path, options).Result, Is.EqualTo(ReplayReadResult.Corrupted));
        options.Limits = new ReplayReadLimits { MaxStringBytes = 0 };
        Assert.That(ReplayIO.TryReadMetadata(path, options).Result, Is.EqualTo(ReplayReadResult.Corrupted));
    }

    [Test]
    public void InputBudgetSpansPlayers()
    {
        var frame = new ReplayFrame(new YargProfile { CurrentInstrument = Instrument.FiveFretGuitar },
            EnginePreset.Default.FiveFretGuitar.Create([], [], false), new GuitarStats(),
            [GameInput.Create(.975, GuitarAction.Fret1, true)]);
        var bytes = new ReplayData(new(), new(), new(), false, [frame, frame], [0.5]).Serialize().ToArray();
        var limits = new ReplayReadLimits { MaxInputs = 2, MaxPlayers = 2 };
        var options = new ReplayReadOptions { Limits = limits, KeepFrameTimes = true };
        Assert.That(Decode(bytes, options).FrameTimes, Is.EqualTo(new[] { 0.5 }));
        limits.MaxInputs = 1;
        Assert.Throws<InvalidDataException>(() => Decode(bytes, options));
        limits.MaxInputs = 2;
        limits.MaxPlayers = 1;
        Assert.Throws<InvalidDataException>(() => Decode(bytes, options));
    }

    [Test]
    public void AnalysisKeepsGameplayPresetsAndBoundsSkippedStrings()
    {
        var colors = new ColorProfile("Custom");
        var camera = new CameraPreset("Camera");
        var meter = new RockMeterPreset("Meter");
        var bytes = new ReplayData(new() { [colors.Id] = colors }, new() { [camera.Id] = camera },
            new() { [meter.Id] = meter }, false, [], []).Serialize().ToArray();
        var limits = new ReplayReadLimits { MaxPresetsPerType = 1 };
        var options = new ReplayReadOptions { SkipVisualPresets = true, Limits = limits };
        var data = Decode(bytes, options);
        Assert.That(data.GetColorProfile(colors.Id), Is.Null);
        Assert.That(data.GetCameraPreset(camera.Id), Is.Null);
        Assert.That(data.GetRockMeterPreset(meter.Id)!.Name, Is.EqualTo("Meter"));
        limits.MaxPresetsPerType = 0;
        Assert.Throws<InvalidDataException>(() => Decode(bytes, options));
        limits.MaxPresetsPerType = 1;
        limits.MaxStringBytes = 0;
        Assert.Throws<InvalidDataException>(() => Decode(bytes, options));
    }
}
