using MoonscraperChartEditor.Song;
using NUnit.Framework;
using YARG.Core.Chart;

namespace YARG.Core.UnitTests.Parsing
{
    public class MoonSongLoaderTests
    {
        public const uint RESOLUTION = 192;
        public const float TEMPO = 120;
        public const double SECONDS_PER_BEAT = 60 / TEMPO;

        public static double SECONDS(double beat) => SECONDS_PER_BEAT * beat;
        public static uint TICKS(double beat) => (uint) (RESOLUTION * beat);

        internal static MoonSong CreateSong()
        {
            return new MoonSong(RESOLUTION);
        }

        [Test]
        public void NoteTimesMatchTickToTimeAcrossDuplicateTempoMarkers()
        {
            var song = CreateSong();
            // Distinct times make the choice of marker observable at the exact tick.
            song.syncTrack.Tempos.Add(new TempoChange(90, 1, TICKS(2)));
            song.syncTrack.Tempos.Add(new TempoChange(60, 2, TICKS(2)));
            var chart = song.GetChart(MoonSong.MoonInstrument.Guitar, MoonSong.Difficulty.Expert);
            chart.Add(new MoonNote(TICKS(1), (int) MoonNote.GuitarFret.Green));
            chart.Add(new MoonNote(TICKS(2), (int) MoonNote.GuitarFret.Red));
            chart.Add(new MoonNote(TICKS(3), (int) MoonNote.GuitarFret.Yellow));

            var notes = new MoonSongLoader(song, ParseSettings.Default)
                .LoadGuitarTrack(Instrument.FiveFretGuitar)
                .GetDifficulty(Difficulty.Expert).Notes;

            Assert.That(notes, Has.Count.EqualTo(3));
            foreach (var note in notes)
            {
                Assert.That(note.Time, Is.EqualTo(song.TickToTime(note.Tick)));
            }
        }

        [Test]
        public void GuitarNoteLengthsRespectTempoChangesAndZeroLengthNotes()
        {
            var song = CreateSong();
            song.AddTempo(60, TICKS(2));
            var chart = song.GetChart(MoonSong.MoonInstrument.Guitar, MoonSong.Difficulty.Expert);
            chart.Add(new MoonNote(TICKS(1), (int) MoonNote.GuitarFret.Green, TICKS(2)));
            chart.Add(new MoonNote(TICKS(4), (int) MoonNote.GuitarFret.Red));

            var notes = new MoonSongLoader(song, ParseSettings.Default)
                .LoadGuitarTrack(Instrument.FiveFretGuitar)
                .GetDifficulty(Difficulty.Expert).Notes;

            // One beat at 120 BPM followed by one beat at 60 BPM.
            Assert.That(notes[0].TimeLength, Is.EqualTo(1.5));
            Assert.That(notes[1].TimeLength, Is.Zero);
        }
    }
}
