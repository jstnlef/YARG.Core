using System;
using Melanchall.DryWetMidi.Core;

namespace YARG.Core.Extensions
{
    public static class MidiExtensions
    {
        public static void Merge(this MidiFile targetFile, MidiFile sourceFile, bool copyVenue = false)
        {
            // Index 1 to skip the sync track
            for (int sourceIndex = 1; sourceIndex < sourceFile.Chunks.Count; sourceIndex++)
            {
                if (sourceFile.Chunks[sourceIndex] is not TrackChunk sourceTrack)
                    continue;

                // Add immediately if the track has no name,
                // no reasonable way to compare if so
                string sourceName = sourceTrack.GetTrackName();
                if (string.IsNullOrEmpty(sourceName))
                {
                    targetFile.Chunks.Add(sourceTrack);
                    continue;
                }

                // Replace any existing tracks first
                bool isExisting = false;
                for (int targetIndex = 1; targetIndex < targetFile.Chunks.Count; targetIndex++)
                {
                    if (targetFile.Chunks[targetIndex] is not TrackChunk targetTrack)
                        continue;

                    if (sourceName.Equals(targetTrack.GetTrackName(), StringComparison.OrdinalIgnoreCase))
                    {
                        // Venue requires special handling (venue should really be merged based on the individual events)
                        if (copyVenue || !sourceName.Equals("VENUE", StringComparison.OrdinalIgnoreCase))
                        {
                            targetFile.Chunks[targetIndex] = sourceTrack;
                        }

                        isExisting = true;
                        break;
                    }
                }

                // Otherwise, add it
                if (!isExisting)
                    targetFile.Chunks.Add(sourceTrack);
            }
        }

        public static string GetTrackName(this TrackChunk track)
        {
            // Only the last track name at tick zero counts, even when it is unrecognized.
            string name = string.Empty;
            foreach (var midiEvent in track.Events)
            {
                if (midiEvent.DeltaTime != 0)
                {
                    break;
                }

                if (midiEvent is SequenceTrackNameEvent trackName)
                {
                    name = trackName.Text ?? string.Empty;
                }
            }

            return name;
        }
    }
}