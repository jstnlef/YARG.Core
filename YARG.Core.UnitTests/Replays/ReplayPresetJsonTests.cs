using System.Drawing;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YARG.Core.Game;
using YARG.Core.IO;
using YARG.Core.Replays;

namespace YARG.Core.UnitTests.Replays;

public class ReplayPresetJsonTests
{
    [TestCase("123456", 0xFF123456u)]
    [TestCase("CAFE0180", 0x80CAFE01u)]
    [TestCase("invalid", 0xFFFFFFFFu)]
    public void ReadsLegacyColors(string color, uint expected)
    {
        var json = $$$"""{"Name":"Legacy","FiveFretGuitar":{"OpenFret":"{{{color}}}"}}""";
        var profile = ReplayPresetJson.Deserialize<ColorProfile>(json);
        Assert.That((uint) profile.FiveFretGuitar.OpenFret.ToArgb(), Is.EqualTo(expected));
    }

    [Test]
    public void WritesLegacyRgbaAndOmitsRuntimeFields()
    {
        var profile = new ColorProfile("Custom") { Path = "local-only" };
        profile.FiveFretGuitar.OpenFret = Color.FromArgb(128, 202, 254, 1);
        var json = JObject.Parse(ReplayPresetJson.Serialize(profile));
        Assert.That((string?) json["FiveFretGuitar"]!["OpenFret"], Is.EqualTo("CAFE0180"));
        Assert.That(json["Path"], Is.Null);
        Assert.That(json["Version"], Is.Null);
        Assert.That(json["DefaultPreset"], Is.Null);
    }

    [Test]
    public void RoundTripsEmbeddedPresetsWithoutChangingTheirIdentity()
    {
        var colors = new ColorProfile("Guitar");
        colors.Vocals.LeadVocals = Color.FromArgb(128, 255, 0, 1);
        var camera = new CameraPreset("Camera") { FieldOfView = 78.5f };
        var meter = new RockMeterPreset("Meter") { MissDamageMultiplier = 2.5f };
        var replay = new ReplayData(new() { [colors.Id] = colors }, new() { [camera.Id] = camera },
            new() { [meter.Id] = meter }, false, [], []);

        var bytes = replay.Serialize();
        using var buffer = FixedArray<byte>.Alloc(bytes.Length);
        bytes.CopyTo(buffer.Span);
        var restored = new ReplayData(buffer.ToValueStream(), ReplayIO.REPLAY_VERSIONS.CURRENT, default);
        var profile = restored.GetColorProfile(colors.Id)!;
        Assert.That(profile.Id, Is.EqualTo(colors.Id));
        Assert.That(profile.Name, Is.EqualTo(colors.Name));
        Assert.That(profile.Vocals.LeadVocals.ToArgb(), Is.EqualTo(colors.Vocals.LeadVocals.ToArgb()));
        Assert.That(restored.GetCameraPreset(camera.Id)!.FieldOfView, Is.EqualTo(camera.FieldOfView));
        Assert.That(restored.GetRockMeterPreset(meter.Id)!.MissDamageMultiplier, Is.EqualTo(meter.MissDamageMultiplier));
    }
}
