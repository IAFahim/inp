namespace Inp
{
    public struct ContactPoint
    {
        public uint Id;
        public Stick Position;

        public ContactPoint(uint id, int x, int y)
        {
            Id = id;
            Position = new Stick(x, y);
        }
    }

    public struct GestureDelta
    {
        public Stick PanTwice, Rotation;
        public int Pinch;

        public bool HasRotation => Rotation.X != 0 || Rotation.Y != 0;

        public Sample ToSample(ushort action)
        {
            return new Sample
            {
                Action = action, Phase = Phase.Delta, X = PanTwice.X, Y = PanTwice.Y,
                Z = Pinch, W = Rotation.Y
            };
        }
    }

    public static class Gestures
    {
        public static bool TryPair(ContactPoint beforeA, ContactPoint beforeB,
            ContactPoint afterA, ContactPoint afterB, out GestureDelta delta)
        {
            delta = default;
            if (beforeA.Id == beforeB.Id || !Valid(beforeA) || !Valid(beforeB) || !Valid(afterA) || !Valid(afterB))
                return false;
            if (beforeA.Id == afterB.Id)
            {
                ContactPoint swap = afterA;
                afterA = afterB;
                afterB = swap;
            }
            if (beforeA.Id != afterA.Id || beforeB.Id != afterB.Id) return false;
            Stick before = Difference(beforeB, beforeA);
            Stick after = Difference(afterB, afterA);
            Stick moveA = Difference(afterA, beforeA);
            Stick moveB = Difference(afterB, beforeB);
            delta.PanTwice = new Stick(moveA.X + moveB.X, moveA.Y + moveB.Y);
            delta.Pinch = (int)Controls.Sqrt(Controls.Squared(after.X, after.Y)) -
                          (int)Controls.Sqrt(Controls.Squared(before.X, before.Y));
            delta.Rotation = Controls.Relative(before, after);
            return true;
        }

        public static bool TrySwipe(ContactPoint start, ContactPoint end, long elapsedTicks,
            int maxTicks, int minDistance, out Direction8 direction)
        {
            direction = Direction8.Center;
            if (start.Id != end.Id || !Valid(start) || !Valid(end) || elapsedTicks < 0 || elapsedTicks > maxTicks)
                return false;
            direction = Controls.Sector(Difference(end, start), minDistance);
            return direction != Direction8.Center;
        }

        static bool Valid(ContactPoint point)
        {
            return point.Position.X >= -Controls.One && point.Position.X <= Controls.One &&
                   point.Position.Y >= -Controls.One && point.Position.Y <= Controls.One;
        }

        static Stick Difference(ContactPoint a, ContactPoint b)
        {
            return new Stick(a.Position.X - b.Position.X, a.Position.Y - b.Position.Y);
        }
    }
}
