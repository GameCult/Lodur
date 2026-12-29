using Lodur;

namespace Lodur.Core.Tests;

public sealed class ExternalStrainTests
{
    private const double Dt = 0.01;
    private static readonly float[] ZeroPoint = { 0f };
    private static readonly BoxStimulus[] NoBoxes = Array.Empty<BoxStimulus>();

    private static Actor MakeActor(DriveParameters? drive = null, double pull = 0.0) =>
        new(Dt, 1, new NerveParameters(), new WithdrawalParameters(), drive ?? new DriveParameters(), PainBoxBrain.Make(pull));

    [Fact]
    public void Explicit_zero_external_strain_matches_default_bit_exact()
    {
        var a = MakeActor();
        var b = MakeActor();
        var sA = new float[2];
        var sB = new float[2];
        var qA = new Quat[2];
        var qB = new Quat[2];
        var box = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 0.8 } };

        for (var i = 0; i < 300; i++)
        {
            var eA = a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, i < 150 ? box : NoBoxes, sA, qA);
            var eB = b.Tick(ZeroPoint, ZeroPoint, ZeroPoint, i < 150 ? box : NoBoxes, sB, qB, externalStrain: 0.0);
            Assert.Equal(eA, eB);
            Assert.Equal(BitConverter.DoubleToInt64Bits(a.Drive.Pain), BitConverter.DoubleToInt64Bits(b.Drive.Pain));
            Assert.Equal(BitConverter.DoubleToInt64Bits(a.Drive.Strain), BitConverter.DoubleToInt64Bits(b.Drive.Strain));
            Assert.Equal(BitConverter.DoubleToInt64Bits(a.Drive.Arousal), BitConverter.DoubleToInt64Bits(b.Drive.Arousal));
            Assert.Equal(BitConverter.DoubleToInt64Bits(a.Drive.Resolve), BitConverter.DoubleToInt64Bits(b.Drive.Resolve));
            Assert.Equal(a.Drive.WillBroken, b.Drive.WillBroken);
            Assert.Equal(a.GoalIndex, b.GoalIndex);
        }
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Invalid_external_strain_is_rejected(double bad)
    {
        var a = MakeActor();
        var s = new float[2];
        var q = new Quat[2];
        Assert.Throws<ArgumentException>(() => a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: bad));
    }

    [Fact]
    public void External_strain_raises_strain_and_arousal_drains_resolve_and_saturates_below_one()
    {
        var p = new DriveParameters();
        var a = MakeActor(p, pull: 0.0);
        var s = new float[2];
        var q = new Quat[2];

        // Tick 1: immediate Strain and Arousal rise, Resolve begins draining.
        a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.85);
        Assert.True(a.Drive.Strain > 0.0);
        Assert.True(a.Drive.Arousal > 0.0);
        Assert.True(a.Drive.Resolve < 1.0);

        var broke = false;
        var crossedCowerArousal = false;
        for (var i = 1; i < 3000; i++)
        {
            var ev = a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.85);
            if ((ev & TickEvents.WillBroke) != 0) broke = true;
            if (a.Drive.Arousal >= 0.75) crossedCowerArousal = true;
            Assert.InRange(a.Drive.Strain, 0.0, 1.0);
            Assert.InRange(a.Drive.Arousal, 0.0, 1.0);
        }

        Assert.True(broke, "sustained externalStrain should break Resolve");
        Assert.True(crossedCowerArousal, "externalStrain=0.85 should push Arousal past 0.75");
        var expectedStrainEq = 0.85 / (0.85 + p.StrainRecover);
        var expectedArousalEq = (p.ArousalRise * 0.85) / (p.ArousalRise * 0.85 + p.ArousalDecay);
        Assert.Equal(expectedStrainEq, a.Drive.Strain, 4);
        Assert.Equal(expectedArousalEq, a.Drive.Arousal, 4);
    }

    [Fact]
    public void External_strain_saturates_even_when_strain_recover_is_zero_and_does_not_drag_higher_physical_strain_down()
    {
        var a = MakeActor(new DriveParameters { StrainRecover = 0.0 }, pull: 1.0);
        var s = new float[2];
        var q = new Quat[2];

        for (var i = 0; i < 1000; i++)
        {
            a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 5.0);
            Assert.True(a.Drive.Strain <= 1.0, $"Strain exceeded 1.0: {a.Drive.Strain}");
        }
        Assert.Equal(1.0, a.Drive.Strain, 6);

        // Push physical Strain above 1.0 via high afferent pain while holding; externalStrain must not pull it below 1.0.
        var b = MakeActor(new DriveParameters { StrainRecover = 0.01 }, pull: 1.0);
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };
        for (var i = 0; i < 300; i++)
        {
            b.Tick(ZeroPoint, ZeroPoint, ZeroPoint, hotBox, s, q, externalStrain: 0.0);
        }
        var physicalStrain = b.Drive.Strain;
        Assert.True(physicalStrain > 1.0, $"expected physical strain > 1.0, got {physicalStrain}");

        b.Tick(ZeroPoint, ZeroPoint, ZeroPoint, hotBox, s, q, externalStrain: 0.85);
        Assert.True(b.Drive.Strain >= physicalStrain - 0.05, "externalStrain must not drag higher physical strain downward");
    }

    [Fact]
    public void Clearing_external_strain_allows_strain_and_arousal_to_decay_and_zero_snap()
    {
        var p = new DriveParameters { ZeroSnapEpsilon = 1e-3 };
        var a = MakeActor(p, pull: 1.0);
        var s = new float[2];
        var q = new Quat[2];

        for (var i = 0; i < 100; i++)
        {
            a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.85);
        }
        Assert.True(a.Drive.Strain > 0.4);
        Assert.True(a.Drive.Arousal > 0.3);

        for (var i = 0; i < 10000; i++)
        {
            a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.0);
        }
        Assert.Equal(0.0, a.Drive.Strain);
        Assert.Equal(0.0, a.Drive.Arousal);
    }

    [Fact]
    public void External_strain_steady_state_ticks_allocate_zero_bytes()
    {
        var a = MakeActor();
        var s = new float[2];
        var q = new Quat[2];

        // Warm up JIT
        for (var i = 0; i < 10; i++)
        {
            a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.85);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 300; i++)
        {
            a.Tick(ZeroPoint, ZeroPoint, ZeroPoint, NoBoxes, s, q, externalStrain: 0.85);
        }
        var after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }
}
