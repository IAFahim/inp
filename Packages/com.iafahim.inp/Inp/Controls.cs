using System;

namespace Inp
{
    [Serializable]
    public struct Stick
    {
        public int X, Y;

        public Stick(int x, int y) { X = x; Y = y; }
        public Sample ToSample(ushort action) => Sample.Axis(action, X, Y);
    }

    public enum Direction8 : byte { Center, East, NorthEast, North, NorthWest, West, SouthWest, South, SouthEast }

    public static partial class Controls
    {
        public const int One = 32767;

        public static Stick Wasd(bool up, bool left, bool down, bool right)
        {
            int x = (right ? One : 0) - (left ? One : 0);
            int y = (up ? One : 0) - (down ? One : 0);
            return x == 0 || y == 0 ? new Stick(x, y) : Normalize(x, y);
        }

        public static Stick Shape(Stick value, int deadZone = 0, int saturation = One, bool quadratic = false)
        {
            if (deadZone < 0 || saturation > One || deadZone >= saturation) return default;
            int x = ClampAxis(value.X);
            int y = ClampAxis(value.Y);
            int length = (int)Sqrt(Squared(x, y));
            if (length <= deadZone) return default;
            if (length >= saturation)
            {
                if ((x == 1 || x == -1) && Abs(y) > One / 2)
                    return new Stick(x, y < 0 ? -One + 1 : One - 1);
                if ((y == 1 || y == -1) && Abs(x) > One / 2)
                    return new Stick(x < 0 ? -One + 1 : One - 1, y);
                return Normalize(x, y);
            }
            int magnitude = (length - deadZone) * One / (saturation - deadZone);
            if (quadratic) magnitude = magnitude * magnitude / One;
            return new Stick(x * magnitude / length, y * magnitude / length);
        }

        public static Stick Rotate(Stick local, Stick right)
        {
            Stick basis = Normalize(right.X, right.Y);
            int x = ClampAxis(local.X);
            int y = ClampAxis(local.Y);
            return new Stick(ClampAxis((x * basis.X - y * basis.Y) / One),
                ClampAxis((x * basis.Y + y * basis.X) / One));
        }

        public static Stick Unrotate(Stick world, Stick right)
        {
            Stick basis = Normalize(right.X, right.Y);
            int x = ClampAxis(world.X);
            int y = ClampAxis(world.Y);
            return new Stick(ClampAxis((x * basis.X + y * basis.Y) / One),
                ClampAxis((y * basis.X - x * basis.Y) / One));
        }

        public static Direction8 Sector(Stick value, int threshold = 1)
        {
            if (threshold < 1 || Squared(value.X, value.Y) < (ulong)threshold * (uint)threshold)
                return Direction8.Center;
            long x = Abs(value.X);
            long y = Abs(value.Y);
            if (y * 32768 <= x * 13573) return value.X > 0 ? Direction8.East : Direction8.West;
            if (x * 32768 <= y * 13573) return value.Y > 0 ? Direction8.North : Direction8.South;
            if (value.Y > 0) return value.X > 0 ? Direction8.NorthEast : Direction8.NorthWest;
            return value.X > 0 ? Direction8.SouthEast : Direction8.SouthWest;
        }

        public static bool Gate(int value, bool held, int enter, int leave)
        {
            if (leave >= enter) return held;
            return held ? value > leave : value >= enter;
        }

        public static bool TryGate(ushort action, int value, int enter, int leave, ref bool held, out Sample edge)
        {
            bool next = Gate(value, held, enter, leave);
            edge = default;
            if (next == held) return false;
            held = next;
            edge = Sample.Button(action, held);
            return true;
        }

        static int ClampAxis(int value) => value > One ? One : value < -One ? -One : value;
        static long Abs(long value) => value < 0 ? -value : value;

        internal static ulong Squared(int x, int y) => (ulong)((long)x * x) + (ulong)((long)y * y);

        internal static uint Sqrt(ulong value)
        {
            ulong result = 0;
            ulong bit = 1UL << 62;
            while (bit > value) bit >>= 2;
            while (bit != 0)
            {
                if (value >= result + bit)
                {
                    value -= result + bit;
                    result = (result >> 1) + bit;
                }
                else result >>= 1;
                bit >>= 2;
            }
            return (uint)result;
        }

        internal static Stick Normalize(long x, long y)
        {
            long scale = Abs(x) > Abs(y) ? Abs(x) : Abs(y);
            if (scale == 0) return default;
            int u = (int)(x * One / scale);
            int v = (int)(y * One / scale);
            const long square = (long)One * One;
            long length = Sqrt(Squared(u, v) * (ulong)square);
            return new Stick((int)(u * square / length), (int)(v * square / length));
        }
    }
}
