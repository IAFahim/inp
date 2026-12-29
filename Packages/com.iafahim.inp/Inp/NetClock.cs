namespace Inp
{
    public static class NetClock
    {
        public static bool TryTick(long timestamp, long anchorTime, long anchorTick,
            long unitsPerSecond, int ticksPerSecond, int delayTicks, out long tick)
        {
            tick = 0;
            if (timestamp < 0 || anchorTime < 0 || anchorTick < 0 || anchorTick == long.MaxValue
                || unitsPerSecond < 1 || ticksPerSecond < 1 || delayTicks < 0
                || unitsPerSecond > long.MaxValue / ticksPerSecond)
                return false;

            bool earlier = timestamp < anchorTime;
            long elapsed = earlier ? anchorTime - timestamp : timestamp - anchorTime;
            long seconds = elapsed / unitsPerSecond;
            long remainder = (elapsed % unitsPerSecond) * ticksPerSecond;
            long fraction = remainder / unitsPerSecond;
            if (earlier && remainder % unitsPerSecond != 0) fraction++;
            if (seconds > (long.MaxValue - fraction) / ticksPerSecond) return false;
            long offset = seconds * ticksPerSecond + fraction;
            if (!earlier && offset > long.MaxValue - anchorTick) return false;
            long mapped = earlier ? anchorTick - offset : anchorTick + offset;
            if (mapped < -delayTicks || mapped >= long.MaxValue - delayTicks) return false;
            tick = mapped + delayTicks;
            return true;
        }

        public static bool TryEstimateTick(long timestamp, long sentAt, long receivedAt, long serverTick,
            long unitsPerSecond, int ticksPerSecond, int delayTicks, out long tick)
        {
            tick = 0;
            if (sentAt < 0 || receivedAt < sentAt) return false;
            long midpoint = sentAt + (receivedAt - sentAt) / 2;
            return TryTick(timestamp, midpoint, serverTick, unitsPerSecond, ticksPerSecond, delayTicks, out tick);
        }
    }
}
