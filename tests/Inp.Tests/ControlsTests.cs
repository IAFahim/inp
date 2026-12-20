using Xunit;
using static Inp.Controls;

namespace Inp.Tests;

public unsafe class ControlsTests
{
    [Fact]
    public void WasdCancelsOppositesAndClampsDiagonalSpeed()
    {
        Assert.Equal(default, Wasd(true, true, true, true));
        Assert.Equal(new Stick(0, One), Wasd(true, true, false, true));
        Assert.Equal(new Stick(-One, 0), Wasd(false, true, false, false));
        Stick diagonal = Wasd(true, false, false, true);
        Assert.Equal(new Stick(23169, 23169), diagonal);
        Assert.InRange(2 * diagonal.X * diagonal.X, (One - 2) * (One - 2), One * One);
        Assert.Equal(Sample.Axis(4, diagonal.X, diagonal.Y), diagonal.ToSample(4));
    }

    [Fact]
    public void RadialShapeHandlesDeadZoneSaturationAndIntExtremes()
    {
        Assert.Equal(default, Shape(new Stick(3, 4), 5, 10));
        Assert.Equal(default, Shape(new Stick(12000, 4000), 1024, 1024));
        Assert.Equal(new Stick(One / 2, 0), Shape(new Stick(7, 0), 5, 9));
        Assert.Equal(new Stick(-8191, 0), Shape(new Stick(-7, 0), 5, 9, quadratic: true));
        Assert.Equal(new Stick(One, 0), Shape(new Stick(9, 0), 5, 9));
        Assert.Equal(new Stick(-23169, 23169), Shape(new Stick(int.MinValue, int.MaxValue)));
        var random = new Random(992813);
        for (int i = 0; i < 5000; i++)
        {
            int x = random.Next(-One, One + 1);
            int y = random.Next(-One, One + 1);
            Stick vector = Shape(new Stick(x, y));
            Assert.True((long)vector.X * vector.X + (long)vector.Y * vector.Y <= One * One);
            Assert.Equal(new Stick(-vector.X, -vector.Y), Shape(new Stick(-x, -y)));
        }
    }

    [Fact]
    public void RotationUsesCameraRightAndCanBeInverted()
    {
        var input = new Stick(1000, 22000);
        var right = new Stick(0, 20);
        Assert.Equal(new Stick(-22000, 1000), Rotate(input, right));
        Assert.Equal(input, Unrotate(Rotate(input, right), right));
        var diagonal = new Stick(-10, -10);
        Stick roundTrip = Unrotate(Rotate(input, diagonal), diagonal);
        Assert.InRange(roundTrip.X, input.X - 4, input.X + 4);
        Assert.InRange(roundTrip.Y, input.Y - 4, input.Y + 4);
        Assert.Equal(default, Rotate(input, default));
    }

    [Fact]
    public void EightWaySectorsHandleTheEntireSignedDomain()
    {
        var vectors = new[] { default, new Stick(1, 0), new Stick(1, 1), new Stick(0, 1), new Stick(-1, 1),
            new Stick(-1, 0), new Stick(-1, -1), new Stick(0, -1), new Stick(1, -1) };
        for (int i = 0; i < vectors.Length; i++) Assert.Equal((Direction8)i, Sector(vectors[i]));
        Assert.Equal(Direction8.SouthWest, Sector(new Stick(int.MinValue, int.MinValue), int.MaxValue));
        Assert.Equal(Direction8.Center, Sector(new Stick(3, 4), 6));
        Assert.Equal(Direction8.NorthEast, Sector(new Stick(3, 4), 5));
        Assert.Equal(Direction8.East, Sector(new Stick(1000, 414)));
        Assert.Equal(Direction8.NorthEast, Sector(new Stick(1000, 415)));
    }

    [Fact]
    public void CrossingTheHysteresisBandCreatesOneDownAndOneUp()
    {
        bool held = false;
        Assert.False(TryGate(3, 49, 50, 20, ref held, out _));
        Assert.True(TryGate(3, 50, 50, 20, ref held, out Sample down));
        Assert.Equal(Sample.Button(3, true), down);
        Assert.False(TryGate(3, 49, 50, 20, ref held, out _));
        Assert.False(TryGate(3, 21, 50, 20, ref held, out _));
        Assert.False(TryGate(3, -1, 40, 40, ref held, out _));
        Assert.True(TryGate(3, 20, 50, 20, ref held, out Sample up));
        Assert.Equal(Sample.Button(3, false), up);
        Assert.False(held);
    }

    static AimTarget Target(uint id, int x, int y, uint generation = 1)
    {
        return new AimTarget { Id = id, Generation = generation, Offset = new Stick(x, y) };
    }

    static AimSettings Settings => new AimSettings { Range = 100, ConeCos = 0, TurnCos = -One };

    [Fact]
    public void AimTiesAreStableAcrossPermutationsAndGenerationReuse()
    {
        AimTarget[] targets = { Target(10, 60, 20), Target(3, 60, -20), Target(1, 90, 30),
            Target(3, 60, 20, 2), Target(4, 100, 1), Target(5, -1, 0), Target(2, 1, 0, 0) };
        var random = new Random(776);
        var settings = Settings;
        fixed (AimTarget* candidates = targets)
        {
            for (int i = 0; i < 200; i++)
            {
                random.Shuffle(targets);
                Assert.True(TryAim(new Stick(1, 0), candidates, targets.Length, settings, default, out AimResult aim));
                Assert.Equal(3U, aim.Id);
                Assert.Equal(1U, aim.Generation);
                Assert.True(aim.Direction.Y < 0);
            }
        }
    }

    [Fact]
    public void RetentionBonusAppliesOnlyToTheSameLiveGenerationInsideTheCone()
    {
        AimTarget* targets = stackalloc AimTarget[2];
        targets[0] = Target(3, 80, 0);
        targets[1] = Target(5, 80, 5);
        var settings = Settings;
        settings.RetainBonus = 300;
        var previous = new AimResult { Id = 5, Generation = 1 };
        var desired = new Stick(1, 0);
        Assert.True(TryAim(desired, targets, 2, settings, previous, out AimResult aim));
        Assert.Equal(5U, aim.Id);
        targets[1].Generation++;
        Assert.True(TryAim(desired, targets, 2, settings, previous, out aim));
        Assert.Equal(3U, aim.Id);
        previous.Generation++;
        settings.ConeCos = One;
        Assert.True(TryAim(desired, targets, 2, settings, previous, out aim));
        Assert.Equal(3U, aim.Id);
    }

    [Fact]
    public void LeadAndTurnLimitUseThePredictedDirection()
    {
        var target = Target(7, 8, 0);
        target.Velocity = new Stick(-2, 1);
        var settings = Settings;
        settings.LeadTicks = 4;
        settings.TurnCos = 16384;
        var desired = new Stick(1, 0);
        Assert.True(TryAim(desired, &target, 1, settings, default, out AimResult aim));
        Assert.InRange(aim.Direction.X, 16383, 16385);
        Assert.InRange(aim.Direction.Y, 28375, 28379);
        target.Velocity.Y = -1;
        Assert.True(TryAim(desired, &target, 1, settings, default, out aim));
        Assert.InRange(aim.Direction.Y, -28379, -28375);
        settings.TurnCos = One;
        Assert.True(TryAim(desired, &target, 1, settings, default, out aim));
        Assert.Equal(new Stick(One, 0), aim.Direction);
        settings.ConeCos = 1;
        Assert.False(TryAim(desired, &target, 1, settings, default, out aim));
        Assert.Equal(new Stick(One, 0), aim.Direction);
        Assert.False(TryAim(default, &target, 1, settings, default, out _));
    }

    [Fact]
    public void LeadAndRangeHaveDefinedBehaviorAtIntLimits()
    {
        var settings = Settings;
        settings.LeadTicks = ushort.MaxValue;
        settings.Range = int.MaxValue;
        settings.ConeCos = -One;
        var target = Target(2, int.MaxValue, 0);
        target.Velocity = new Stick(int.MinValue, int.MaxValue);
        var desired = new Stick(int.MinValue, int.MinValue);
        Assert.True(TryAim(desired, &target, 1, settings, default, out AimResult aim));
        Assert.Equal(Direction8.NorthWest, Sector(aim.Direction));
        target.Offset.X = int.MinValue;
        Assert.False(TryAim(desired, &target, 1, settings, default, out _));
        settings.LeadTicks++;
        Assert.False(TryAim(desired, &target, 1, settings, default, out _));
    }

    [Fact]
    public void PairTracksIdentityAcrossReorderingAndReportsPanPinchAndTwist()
    {
        var a = new ContactPoint(10, -3, 0);
        var b = new ContactPoint(11, 3, 0);
        var movedA = new ContactPoint(10, 2, -2);
        var movedB = new ContactPoint(11, 2, 7);
        Assert.True(Gestures.TryPair(a, b, movedB, movedA, out GestureDelta delta));
        Assert.Equal(new Stick(4, 5), delta.PanTwice);
        Assert.Equal(3, delta.Pinch);
        Assert.True(delta.HasRotation);
        Assert.Equal(new Stick(0, One), delta.Rotation);
        Assert.Equal(new Sample { Action = 1, Phase = Phase.Delta, X = 4, Y = 5, Z = 3, W = One }, delta.ToSample(1));
        Assert.True(Gestures.TryPair(b, a, movedA, movedB, out GestureDelta swapped));
        Assert.Equal(delta, swapped);
        Assert.False(Gestures.TryPair(a, b, movedA, movedA, out _));
        movedA.Id++;
        Assert.False(Gestures.TryPair(a, b, movedA, movedB, out _));
    }

    [Fact]
    public void ACollapsedPairHasNoTwistAndSwipeRequiresTheSameContactAndTimeBudget()
    {
        var a = new ContactPoint(0, 0, 0);
        var b = new ContactPoint(1, 3, 4);
        var end = new ContactPoint(0, 3, 4);
        Assert.True(Gestures.TryPair(a, b, end, b, out GestureDelta delta));
        Assert.False(delta.HasRotation);
        Assert.Equal(-5, delta.Pinch);
        Assert.True(Gestures.TrySwipe(a, end, 8, 8, 5, out Direction8 direction));
        Assert.Equal(Direction8.NorthEast, direction);
        Assert.False(Gestures.TrySwipe(a, end, 9, 8, 5, out _));
        Assert.False(Gestures.TrySwipe(a, b, 1, 8, 5, out _));
        Assert.False(Gestures.TrySwipe(a, end, 1, 8, 6, out _));
        end.Position.X = int.MaxValue;
        Assert.False(Gestures.TrySwipe(a, end, 1, 8, 6, out _));
    }
}
