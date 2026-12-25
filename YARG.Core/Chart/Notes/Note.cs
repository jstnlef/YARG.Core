using System;
using System.Collections;
using System.Collections.Generic;

namespace YARG.Core.Chart
{
    [Flags]
    public enum NoteFlags
    {
        None = 0,

        StarPower      = 1 << 0,
        StarPowerStart = 1 << 1,
        StarPowerEnd   = 1 << 2,

        Solo      = 1 << 3,
        SoloStart = 1 << 4,
        SoloEnd   = 1 << 5,

        Tremolo      = 1 << 6,
        Trill      = 1 << 7,
        LaneStart = 1 << 8,
        LaneEnd   = 1 << 9,

        BigRockEnding = 1 << 10,
        CodaStart = 1 << 11,
        CodaEnd = 1 << 12,
    }

    public abstract class Note<TNote> : ChartEvent, ICloneable<TNote>
        where TNote : Note<TNote>
    {
        public struct AllNotesEnumerator
        {
            private readonly TNote _note;
            private int _index;

            public AllNotesEnumerator(TNote note)
            {
                _note = note;
                _index = -1;
            }

            public TNote Current => _index == 0
                ? _note
                : _note.ChildNotes[_index - 1];

            public bool MoveNext()
            {
                _index++;
                return _index <= _note.ChildNotes.Count;
            }

            public void Reset()
            {
                _index = -1;
            }

            public AllNotesEnumerator GetEnumerator()
            {
                return this;
            }
        }

        /// <summary>A live read-only view that supports allocation-free foreach, even for single notes.</summary>
        public readonly struct ChildNoteCollection : IReadOnlyList<TNote>
        {
            private static readonly List<TNote> Empty = new();
            private readonly Note<TNote>? _note;

            internal ChildNoteCollection(Note<TNote> note) => _note = note;

            private List<TNote> Items => _note?._childNotes ?? Empty;

            public int Count => _note?._childNotes?.Count ?? 0;
            public TNote this[int index] => Items[index];
            public List<TNote>.Enumerator GetEnumerator() => Items.GetEnumerator();

            IEnumerator<TNote> IEnumerable<TNote>.GetEnumerator() => GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private List<TNote>? _childNotes;
        protected List<TNote> MutableChildNotes => _childNotes ??= new();

        private NoteFlags _flags;
        public  NoteFlags Flags;

        private TNote? _originalPreviousNote;
        private TNote? _originalNextNote;

        public TNote? PreviousNote;
        public TNote? NextNote;

        public uint SustainTicksHeld;

        public TNote? Parent { get; private set; }
        public ChildNoteCollection ChildNotes => new(this);

        /// <summary>
        /// Returns this note's parent, and if it's null, returns itself instead.
        /// </summary>
        public TNote ParentOrSelf => Parent ?? (TNote) this;
        public bool  IsChord      => _childNotes is { Count: > 0 };

        public bool IsParent => Parent == null;
        public bool IsChild  => !IsParent;

        public bool IsStarPower      => (Flags & NoteFlags.StarPower) != 0;
        public bool IsStarPowerStart => (Flags & NoteFlags.StarPowerStart) != 0;
        public bool IsStarPowerEnd   => (Flags & NoteFlags.StarPowerEnd) != 0;

        public bool IsSolo => (Flags & NoteFlags.Solo) != 0;
        public bool IsSoloStart => (Flags & NoteFlags.SoloStart) != 0;
        public bool IsSoloEnd   => (Flags & NoteFlags.SoloEnd) != 0;

        public bool IsTremolo => (Flags & NoteFlags.Tremolo) != 0;
        public bool IsTrill => (Flags & NoteFlags.Trill) != 0;

        public bool IsLane => IsTremolo || IsTrill;
        public bool IsLaneStart => (Flags & NoteFlags.LaneStart) != 0;
        public bool IsLaneEnd   => (Flags & NoteFlags.LaneEnd) != 0;

        // IsLane, IsLaneStart, and IsLaneEnd reflect only regular trill and tremolo lanes.
        // For note types that support other independent lane types (e.g. kick lanes on drums), override
        // this field to account for those types when you want to batch all lane types together (e.g.
        // when tracking LanedNotesHit in gameplay stats)
        public virtual bool IsAnyLane => IsLane;

        public bool IsBigRockEnding => (Flags & NoteFlags.BigRockEnding) != 0;
        public bool IsCodaStart     => (Flags & NoteFlags.CodaStart) != 0;
        public bool IsCodaEnd       => (Flags & NoteFlags.CodaEnd) != 0;

        public virtual int LaneNote => -1;

        /// <summary>
        /// Returns an enumerator that contains all child notes and the parent note itself (allocation free).
        /// </summary>
        public AllNotesEnumerator AllNotes => new((TNote) this);

        public bool WasHit;
        public bool WasMissed;

        protected Note(NoteFlags flags, double time, double timeLength, uint tick, uint tickLength)
            : base(time, timeLength, tick, tickLength)
        {
            Flags = _flags = flags;
        }

        protected Note(Note<TNote> other) : base(other)
        {
            Flags = _flags = other._flags;

            // Child notes are not added here, since this is called before the inheritor's constructor is
        }

        public virtual void AddChildNote(TNote note)
        {
            if (note.Tick != Tick)
            {
                throw new InvalidOperationException("Child note being added is not on the same tick!");
            }

            if (note.ChildNotes.Count > 0)
            {
                throw new InvalidOperationException("Child note being added has its own children!");
            }

            note.Parent = (TNote) this;
            // Most instrument chords have just one child. Vocal phrases use their own add path.
            _childNotes ??= new(1);
            _childNotes.Add(note);
        }

        // Chart transformations manage instrument-specific masks and links separately.
        internal void RemoveChildNote(TNote note)
        {
            _childNotes?.Remove(note);
        }

        internal void RemoveChildNoteAt(int index)
        {
            if (_childNotes == null)
                throw new ArgumentOutOfRangeException(nameof(index));

            _childNotes.RemoveAt(index);
        }

        public void SetHitState(bool hit, bool includeChildren)
        {
            WasHit = hit;
            if (!includeChildren)
            {
                return;
            }

            foreach (var childNote in ChildNotes)
            {
                childNote.SetHitState(hit, true);
            }
        }

        public void SetMissState(bool miss, bool includeChildren)
        {
            WasMissed = miss;
            if (!includeChildren)
            {
                return;
            }

            foreach (var childNote in ChildNotes)
            {
                childNote.SetMissState(miss, true);
            }
        }

        // The marker can be on any one note, but the whole chord ends the coda.
        internal bool ChordHasCodaEnd()
        {
            foreach (var chordNote in ParentOrSelf.AllNotes)
            {
                if (chordNote.IsCodaEnd)
                {
                    return true;
                }
            }

            return false;
        }

        public bool WasFullyHit()
        {
            if (!WasHit)
            {
                return false;
            }

            foreach (var childNote in ChildNotes)
            {
                if (!childNote.WasFullyHit())
                {
                    return false;
                }
            }

            return true;
        }

        public bool WasFullyMissed()
        {
            if (!WasMissed)
            {
                return false;
            }

            foreach (var childNote in ChildNotes)
            {
                if (!childNote.WasFullyMissed())
                {
                    return false;
                }
            }

            return true;
        }

        public bool WasFullyHitOrMissed()
        {
            if (!WasMissed && !WasHit)
            {
                return false;
            }

            foreach (var childNote in ChildNotes)
            {
                if (!childNote.WasFullyHitOrMissed())
                {
                    return false;
                }
            }

            return true;
        }

        public void OverridePreviousNote()
        {
            // Prevent overriding previous note more than once without resetting note state
            if(_originalPreviousNote != null)
            {
                throw new InvalidOperationException("Cannot override previous note more than once");
            }

            _originalPreviousNote = PreviousNote;
            PreviousNote = null;
        }

        public void OverrideNextNote()
        {
            // Prevent overriding next note more than once without resetting note state
            if(_originalNextNote != null)
            {
                throw new InvalidOperationException("Cannot override next note more than once");
            }

            _originalNextNote = NextNote;
            NextNote = null;
        }

        public virtual void ResetNoteState()
        {
            Flags = _flags;
            WasHit = false;
            WasMissed = false;
            SustainTicksHeld = 0;

            if(_originalPreviousNote != null)
            {
                PreviousNote = _originalPreviousNote;
            }
            if (_originalNextNote != null)
            {
                NextNote = _originalNextNote;
            }

            _originalPreviousNote = null;
            _originalNextNote = null;

            foreach (var childNote in ChildNotes)
            {
                childNote.ResetNoteState();
            }
        }

        protected static int GetNoteMask(int note)
        {
            // Resulting shift is 1 too high, shifting down by 1 corrects this.
            // Reason for not doing (note - 1) is this breaks open notes. (1 << (0 - 1) == 0x80000000)
            // Shifting down by 1 accounts for open notes and sets the mask to 0.
            int mask = 1 << note;
            mask >>= 1;
            return mask;
        }

        public void CopyValuesFrom(TNote other)
        {
            Time = other.Time;
            TimeLength = other.TimeLength;
            Tick = other.Tick;
            TickLength = other.TickLength;

            _flags = other._flags;
            Flags = other.Flags;

            CopyFlags(other);
        }

        public void ActivateFlag(NoteFlags noteFlag)
        {
            _flags |= noteFlag;
            Flags |= noteFlag;
        }

        public void ClearFlag(NoteFlags noteFlag)
        {
            _flags &= ~noteFlag;
            Flags &= ~noteFlag;
        }

        public void ResetFlags()
        {
            Flags = _flags;
        }

        protected abstract void CopyFlags(TNote other);
        protected abstract TNote CloneNote();

        /// <summary>
        /// Creates a copy of this note with the same set of values.
        /// </summary>
        /// <remarks>
        /// NOTE: Next/previous references and changes in state are not preserved,
        /// notes are re-created from scratch.
        /// </remarks>
        public TNote Clone()
        {
            var newNote = CloneWithoutChildNotes();
            if (ChildNotes.Count > 0)
            {
                newNote._childNotes = new(ChildNotes.Count);
            }

            foreach (var child in ChildNotes)
            {
                newNote.AddChildNote(child.Clone());
            }

            return newNote;
        }

        /// <summary>
        /// Creates a copy of this note with the same set of values, but without the child notes
        /// </summary>
        /// <remarks>
        /// NOTE: Next/previous references and changes in state are not preserved,
        /// notes are re-created from scratch.
        /// </remarks>
        public TNote CloneWithoutChildNotes()
        {
            var newNote = CloneNote();
            return newNote;
        }
    }
}