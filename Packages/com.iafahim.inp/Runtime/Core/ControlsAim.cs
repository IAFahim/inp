using System;

namespace Inp
{
    [Serializable]
    public struct AimTarget
    {
        public uint Id, Generation;
        public Stick Offset, Velocity;
    }

    [Serializable]
    public struct AimSettings
    {
        public int Range, ConeCos, TurnCos, LeadTicks, RetainBonus;
    }

    public struct AimResult
    {
        public uint Id, Generation;
        public Stick Direction;
    }

    public static partial class Controls
    {
        public static unsafe bool TryAim(Stick desired, AimTarget* targets, int count,
            in AimSettings settings, AimResult previous, out AimResult result)
        {
            Stick forward = Normalize(desired.X, desired.Y);
            result = new AimResult { Direction = forward };
            if (targets == null || count < 1 || (forward.X == 0 && forward.Y == 0) ||
                settings.Range <= 0 || Abs(settings.ConeCos) > One || Abs(settings.TurnCos) > One ||
                settings.LeadTicks < 0 || settings.LeadTicks > ushort.MaxValue ||
                settings.RetainBonus < 0 || settings.RetainBonus > One) return false;

            ulong rangeSquared = (ulong)settings.Range * (uint)settings.Range;
            int bestScore = int.MinValue;
            ulong bestDistance = ulong.MaxValue;
            Stick chosen = default;
            for (int i = 0; i < count; i++)
            {
                ref AimTarget target = ref targets[i];
                if (target.Generation == 0) continue;
                ulong distance = Squared(target.Offset.X, target.Offset.Y);
                if (distance == 0 || distance > rangeSquared) continue;
                long x = target.Offset.X + (long)target.Velocity.X * settings.LeadTicks;
                long y = target.Offset.Y + (long)target.Velocity.Y * settings.LeadTicks;
                if (x == 0 && y == 0) continue;
                Stick direction = Normalize(x, y);
                int score = Relative(forward, direction).X;
                if (score < settings.ConeCos) continue;
                if (target.Id == previous.Id && target.Generation == previous.Generation)
                    score += settings.RetainBonus;
                if (score < bestScore) continue;
                if (score == bestScore)
                {
                    if (distance > bestDistance) continue;
                    if (distance == bestDistance && !Earlier(target, direction, result, chosen)) continue;
                }
                bestScore = score;
                bestDistance = distance;
                result.Id = target.Id;
                result.Generation = target.Generation;
                chosen = direction;
            }
            if (result.Generation == 0) return false;
            result.Direction = Turn(forward, chosen, settings.TurnCos);
            return true;
        }

        static bool Earlier(in AimTarget candidate, Stick direction, AimResult current, Stick chosen)
        {
            if (candidate.Id != current.Id) return candidate.Id < current.Id;
            if (candidate.Generation != current.Generation) return candidate.Generation < current.Generation;
            if (direction.X != chosen.X) return direction.X < chosen.X;
            return direction.Y < chosen.Y;
        }

        internal static Stick Relative(Stick from, Stick to)
        {
            long dot = (long)from.X * to.X + (long)from.Y * to.Y;
            long cross = (long)from.X * to.Y - (long)from.Y * to.X;
            return Normalize(dot, cross);
        }

        static Stick Turn(Stick forward, Stick target, int limitCos)
        {
            if (limitCos == One) return forward;
            Stick angle = Relative(forward, target);
            if (angle.X >= limitCos) return target;
            int sine = (int)Sqrt((ulong)(One * One - limitCos * limitCos));
            if (angle.Y < 0) sine = -sine;
            return Normalize((long)forward.X * limitCos - (long)forward.Y * sine,
                (long)forward.Y * limitCos + (long)forward.X * sine);
        }
    }
}
