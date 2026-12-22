using System.Numerics;
using MVRSharp.Types;

namespace MVRSharp.Tests;

public class FormatTests
{
    [Fact]
    public void MatrixRoundTripsInDoublePrecision()
    {
        var matrix = MvrMatrix.Parse("{0.158127,-0.987419,0.000000}{0.987419,0.158127,0.000000} {0,0,1}{6020939.200123,-2838.588955,1e-3}");
        Assert.Equal(-0.987419, matrix.U2);
        Assert.Equal(6020939.200123, matrix.O1);
        Assert.Equal("{0.158127,-0.987419,0}{0.987419,0.158127,0}{0,0,1}{6020939.200123,-2838.588955,0.001}", matrix.ToString());
        Assert.Equal(matrix, MvrMatrix.Parse(matrix.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{1,0,0}{0,1,0}{0,0,1}")]
    [InlineData("{1,0,0}{0,1,0}{0,0,1}{0,0}")]
    [InlineData("{1,0,0}{0,1,0}{0,0,1}{0,0,NaN}")]
    [InlineData("{1,0,0}{0,1,0}{0,0,1}{0,0,0}x")]
    public void InvalidMatrices(string text) => Assert.False(MvrMatrix.TryParse(text, out _));

    [Fact]
    public void MatricesCombineLikeSystemNumerics()
    {
        var a = Matrix4x4.CreateRotationX(0.3f) * Matrix4x4.CreateTranslation(1, 2, 3);
        var b = Matrix4x4.CreateRotationZ(1.1f) * Matrix4x4.CreateTranslation(-4, 5, 6);
        var expected = a * b;
        var actual = (MvrMatrix.FromMatrix4x4(a) * MvrMatrix.FromMatrix4x4(b)).ToMatrix4x4();
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
            Assert.Equal(expected[row, column], actual[row, column], 1e-5f);

        var (x, y, z) = MvrMatrix.FromMatrix4x4(a).Transform(7, 8, 9);
        var point = Vector3.Transform(new Vector3(7, 8, 9), a);
        Assert.Equal(point.X, x, 1e-5);
        Assert.Equal(point.Y, y, 1e-5);
        Assert.Equal(point.Z, z, 1e-5);
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(1e-7, "0.0000001")]
    [InlineData(-1.5e16, "-15000000000000000")]
    [InlineData(1e30, "1e30")]
    public void DoublesHaveNoExponent(double value, string text) => Assert.Equal(text, MvrFormat.FormatDouble(value));

    [Theory]
    [InlineData("4AB19462-A6E3-4C3B-B25A-D8099F78170C")]
    [InlineData("4A B1 94 62 A6 E3 4C 3B B2 5A D8 09 9F 78 17 0C")]
    [InlineData("{4ab19462-a6e3-4c3b-b25a-d8099f78170c}")]
    public void UuidNotations(string text)
    {
        Assert.True(MvrFormat.TryParseUuid(text, out var uuid));
        Assert.Equal("4AB19462-A6E3-4C3B-B25A-D8099F78170C", MvrFormat.FormatUuid(uuid));
    }
}
