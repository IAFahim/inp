using Xunit;
using static Inp.Controls;

namespace Inp.Tests;

public class ControlsShapeBoundaryTests
{
    [Theory]
    [InlineData(32767, 1)]
    [InlineData(32767, -1)]
    [InlineData(-32767, 1)]
    [InlineData(-32767, -1)]
    [InlineData(1, 32767)]
    [InlineData(-1, 32767)]
    [InlineData(1, -32767)]
    [InlineData(-1, -32767)]
    public void SaturatedNearAxisShapeStaysWithinFullDeflection(int x, int y)
    {
        Stick actual = Shape(new Stick(x, y));
        long squared = (long)actual.X * actual.X + (long)actual.Y * actual.Y;
        Assert.True(squared <= (long)One * One, $"Shaped ({x},{y}) to ({actual.X},{actual.Y}), squared radius {squared}.");
    }

    [Theory]
    [InlineData(32767, 1)]
    [InlineData(32767, -1)]
    [InlineData(-32767, 1)]
    [InlineData(-32767, -1)]
    [InlineData(1, 32767)]
    [InlineData(-1, 32767)]
    [InlineData(1, -32767)]
    [InlineData(-1, -32767)]
    public void TunedSaturatedNearAxisShapeStaysWithinFullDeflection(int x, int y)
    {
        Stick actual = Shape(new Stick(x, y), 1024, 16000, quadratic: true);
        long squared = (long)actual.X * actual.X + (long)actual.Y * actual.Y;
        Assert.True(squared <= (long)One * One, $"Shaped ({x},{y}) to ({actual.X},{actual.Y}), squared radius {squared}.");
    }

    [Theory]
    [InlineData(0, 32767, false)]
    [InlineData(1024, 16000, true)]
    public void NearAxisShapePreservesSignAndAxisSymmetry(int deadZone, int saturation, bool quadratic)
    {
        Stick reference = Shape(new Stick(One, 1), deadZone, saturation, quadratic);
        foreach (int sx in new[] { -1, 1 })
        foreach (int sy in new[] { -1, 1 })
        {
            Assert.Equal(new Stick(sx * reference.X, sy * reference.Y),
                Shape(new Stick(sx * One, sy), deadZone, saturation, quadratic));
            Assert.Equal(new Stick(sy * reference.Y, sx * reference.X),
                Shape(new Stick(sy, sx * One), deadZone, saturation, quadratic));
        }
    }

    [Fact]
    public void EveryCanonicalSaturatedSlopeFitsTheUnitDiskAndIsSymmetric()
    {
        for (int y = 0; y <= One; y++)
        {
            Stick positive = Shape(new Stick(One, y));
            long squared = (long)positive.X * positive.X + (long)positive.Y * positive.Y;
            Assert.True(squared <= (long)One * One, $"Canonical slope {y} overshot full deflection.");
            Assert.Equal(new Stick(positive.Y, positive.X), Shape(new Stick(y, One)));
            Assert.Equal(new Stick(-positive.X, positive.Y), Shape(new Stick(-One, y)));
            Assert.Equal(new Stick(positive.X, -positive.Y), Shape(new Stick(One, -y)));
        }
        Assert.Equal(new Stick(One - 1, 1), Shape(new Stick(One, 1)));
    }

    [Theory]
    [InlineData(10000, 8000, 2)]
    [InlineData(16383, 10000, 1)]
    [InlineData(16384, 10000, 1)]
    [InlineData(16385, 16000, 1)]
    [InlineData(32767, 32767, 1)]
    public void SaturatedRawMagnitudeBoundaryPreservesExactIntegerDirection(
        int dominant, int saturation, int expectedMinor)
    {
        foreach (int sx in new[] { -1, 1 })
        foreach (int sy in new[] { -1, 1 })
        foreach (bool quadratic in new[] { false, true })
        {
            Stick expected = new Stick(sx * (One - 1), sy * expectedMinor);
            Assert.Equal(expected, Shape(new Stick(sx * dominant, sy), 1024, saturation, quadratic));
            Assert.Equal(new Stick(expected.Y, expected.X),
                Shape(new Stick(sy, sx * dominant), 1024, saturation, quadratic));
        }
    }

    [Theory]
    [InlineData(16383)]
    [InlineData(16384)]
    [InlineData(16385)]
    public void UnsaturatedNearThresholdKeepsTheExistingMagnitude(int dominant)
    {
        foreach (int sx in new[] { -1, 1 })
        foreach (int sy in new[] { -1, 1 })
        {
            Assert.Equal(new Stick(sx * dominant, sy), Shape(new Stick(sx * dominant, sy)));
            Assert.Equal(new Stick(sy, sx * dominant), Shape(new Stick(sy, sx * dominant)));
        }
    }

    [Theory]
    [InlineData(32767, 0, 0, 32767, false, 32767, 0)]
    [InlineData(-32767, 0, 0, 32767, false, -32767, 0)]
    [InlineData(32767, 32767, 0, 32767, false, 23169, 23169)]
    [InlineData(3, 4, 5, 10, false, 0, 0)]
    [InlineData(7, 0, 5, 9, false, 16383, 0)]
    [InlineData(-7, 0, 5, 9, true, -8191, 0)]
    [InlineData(9, 0, 5, 9, false, 32767, 0)]
    public void ExistingAxialDiagonalAndUnsaturatedShapeControlsRemainExact(
        int x, int y, int deadZone, int saturation, bool quadratic, int expectedX, int expectedY)
    {
        Assert.Equal(new Stick(expectedX, expectedY), Shape(new Stick(x, y), deadZone, saturation, quadratic));
    }
}
