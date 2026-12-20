using System;

namespace Inp
{
    public enum StepKind : byte
    {
        Press, Release, Tap, Hold, Pulse, Chord, Value, Cross, Moved, Quiet, Cancel
    }

    public enum Axis : byte { X, Y, Z, W }

    [Flags]
    public enum StepFlags : byte
    {
        None = 0, Strict = 1, Negated = 2, Contact = 4, Gap = 8, Span = 16, PressOnly = 32
    }

    [Serializable]
    public struct Step
    {
        public StepKind Kind;
        public ushort Action, Qualifier;
        public Axis Axis;
        public StepFlags Flags;
        public int Min, Max, MinGap, MaxGap, MaxSpan;
        public uint Contact;

        public bool IsLevel => Kind == StepKind.Hold || Kind == StepKind.Value || Kind == StepKind.Quiet;

        public static Step Press(ushort action) => new Step { Kind = StepKind.Press, Action = action };

        public static Step Release(ushort action, int minTicks = 0, int maxTicks = 0)
        {
            return new Step { Kind = StepKind.Release, Action = action, Min = minTicks, Max = maxTicks };
        }

        public static Step Tap(ushort action, int maxTicks)
        {
            return new Step { Kind = StepKind.Tap, Action = action, Max = maxTicks };
        }

        public static Step Hold(ushort action, int minTicks = 1, int maxTicks = 0)
        {
            return new Step { Kind = StepKind.Hold, Action = action, Min = minTicks, Max = maxTicks };
        }

        public static Step Pulse(ushort action) => new Step { Kind = StepKind.Pulse, Action = action };

        public static Step Chord(ushort heldAction, ushort pressedAction, int minTicks = 1)
        {
            return new Step { Kind = StepKind.Chord, Qualifier = heldAction, Action = pressedAction, Min = minTicks };
        }

        public static Step Value(ushort action, Axis axis, int min, int max)
        {
            return new Step { Kind = StepKind.Value, Action = action, Axis = axis, Min = min, Max = max };
        }

        public static Step Cross(ushort action, Axis axis, int min, int max)
        {
            return new Step { Kind = StepKind.Cross, Action = action, Axis = axis, Min = min, Max = max };
        }

        public static Step Moved(ushort action, Axis axis, int min, int max)
        {
            return new Step { Kind = StepKind.Moved, Action = action, Axis = axis, Min = min, Max = max };
        }

        public static Step Quiet(ushort action, int ticks)
        {
            return new Step { Kind = StepKind.Quiet, Action = action, Min = ticks };
        }

        public static Step Cancel(ushort action) => new Step { Kind = StepKind.Cancel, Action = action };

        public Step Within(int maxGap, int minGap = 0)
        {
            Step step = this;
            step.Flags |= StepFlags.Gap;
            step.MinGap = minGap;
            step.MaxGap = maxGap;
            return step;
        }

        public Step WithinSpan(int maxSpan)
        {
            Step step = this;
            step.Flags |= StepFlags.Span;
            step.MaxSpan = maxSpan;
            return step;
        }

        public Step Strict(bool pressesOnly = false)
        {
            Step step = this;
            step.Flags |= StepFlags.Strict;
            if (pressesOnly) step.Flags |= StepFlags.PressOnly;
            else step.Flags &= ~StepFlags.PressOnly;
            return step;
        }

        public Step Not()
        {
            Step step = this;
            step.Flags ^= StepFlags.Negated;
            return step;
        }

        public Step ForContact(uint id)
        {
            Step step = this;
            step.Flags |= StepFlags.Contact;
            step.Contact = id;
            return step;
        }

        public static unsafe int Mash(Step* destination, int capacity, ushort action, int presses, int spanTicks)
        {
            if (destination == null || presses < 1 || presses > Matcher.MaxSteps ||
                presses > capacity || spanTicks < 0) return 0;
            for (int i = 0; i < presses; i++) destination[i] = Press(action);
            destination[presses - 1] = Press(action).WithinSpan(spanTicks);
            return presses;
        }
    }
}
