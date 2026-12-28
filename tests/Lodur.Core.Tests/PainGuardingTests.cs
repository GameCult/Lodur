using Lodur;

namespace Lodur.Core.Tests;

public sealed class PainGuardingTests
{
    private static readonly float[] NoPoint = { 0f };
    private static readonly BoxStimulus[] NoBoxes = Array.Empty<BoxStimulus>();

    private static Brain GuardedThrashBrain(double painThreshold = 0.35) => new()
    {
        Goals = new[]
        {
            new GoalSpec
            {
                Id = "compose",
                Priority = 1.0,
                Behaviour = new PoseBehaviour { Keys = new[] { PainBoxBrain.Hold }, FlinchPose = PainBoxBrain.Withdraw, Hold = new HoldParameters { HoldStrength = 0.7f } },
            },
            new GoalSpec
            {
                Id = "pain-thrash",
                Priority = 2.0,
                GuardedByMovementPain = true,
                When = new[] { new Condition(DriveQuantity.Pain, ConditionOp.AtLeast, painThreshold) },
                Behaviour = new PoseBehaviour { Keys = new[] { PainBoxBrain.Withdraw }, FlinchPose = PainBoxBrain.Withdraw, Hold = new HoldParameters { HoldStrength = 0.9f } },
            },
        },
    };

    private static Physiology MakeAnalgesiaPhysiology(out int analgesiaIndex, out int dimIndex, out int lethalIndex)
    {
        var defs = new[]
        {
            new AfflictionDef("Analgesia", PhysiologyClock.Acute, 0, false,
                new[] { new Effect(EffectTarget.Pain, EffectOp.Factor, EffectDriver.Severity, new[] { (0.0, 0.0), (1.0, 0.0) }) }),
            new AfflictionDef("DimConsciousness", PhysiologyClock.Acute, 0, false,
                new[] { new Effect(EffectTarget.Consciousness, EffectOp.Offset, EffectDriver.Severity, new[] { (0.0, -0.71), (1.0, -0.71) }) }),
            new AfflictionDef("LethalHeart", PhysiologyClock.Acute, 0, true, Array.Empty<Effect>()),
        };
        analgesiaIndex = 0;
        dimIndex = 1;
        lethalIndex = 2;

        var root = new[]
        {
            new TissueDef("brain", 10, 1, Consciousness: 1),
            new TissueDef("heart", 10, 4, true, BloodPumping: 1),
            new TissueDef("muscle", 10, 1, Motor: 1),
        };
        var limb = new[] { new TissueDef("muscle", 10, 1, Motor: 1) };
        var plan = new PhysiologyPlan(
            new[] { new PartTissuesDef("Root", Side.Center, root), new PartTissuesDef("A", Side.Center, limb), new PartTissuesDef("B", Side.Center, limb) },
            defs, Array.Empty<Effect>(), PhysioFixtures.DefaultBlood, PhysioFixtures.DefaultRespiration, PhysioFixtures.InertAirway, 8);
        return new Physiology(PhysioFixtures.Body3(), plan, 20.0);
    }

    [Fact]
    public void Movement_pain_latches_only_while_in_guarded_goal_and_exits_thrash_after_latency()
    {
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain());
        var s = new float[2];
        var q = new Quat[2];

        // Movement pain while in unguarded "compose" must NOT latch PainGuarding.
        for (var i = 0; i < 10; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: 0.2);
            Assert.False(a.Drive.PainGuarding);
        }

        // Drive pain above 0.35 without movement pain: enters pain-thrash, still unguarded.
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };
        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.0);
        }

        Assert.Equal(1, a.GoalIndex);
        Assert.False(a.Drive.PainGuarding);

        // One tick of movement pain while in guarded goal latches PainGuarding and schedules exit back to compose.
        a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: 0.05);
        Assert.True(a.Drive.PainGuarding);
        Assert.Equal(1, a.GoalIndex);

        for (var i = 0; i < 10; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: 0.0);
        }

        Assert.Equal(0, a.GoalIndex);
        Assert.True(a.Drive.PainGuarding);
    }

    [Fact]
    public void Analgesia_blocks_pain_guarding_latch()
    {
        var p = MakeAnalgesiaPhysiology(out var analgesia, out _, out _);
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain(), physiology: p);
        var s = new float[2];
        var q = new Quat[2];

        // Enter pain-thrash cleanly before analgesia.
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };
        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        Assert.Equal(1, a.GoalIndex);
        Assert.False(a.Drive.PainGuarding);

        // Apply full analgesia (PainGain == 0). Step once so PainGain == 0 takes effect, then apply movementPain.
        Assert.True(p.Afflict(analgesia, 0, PhysioFixtures.RootMuscle, 1));
        a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: 0.0);
        Assert.Equal(0.0, p.PainGain);

        a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: 0.5);
        Assert.False(a.Drive.PainGuarding);
    }

    [Fact]
    public void Latch_holds_across_slow_pain_decay_without_oscillation_and_releases_when_trigger_drops()
    {
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain());
        var s = new float[2];
        var q = new Quat[2];
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };

        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        Assert.Equal(1, a.GoalIndex);
        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        Assert.True(a.Drive.PainGuarding);

        // Drop external stimulus; Pain decays slowly from > 0.35. PainGuarding must hold until Pain < 0.35 with zero oscillation.
        var goalChanges = 0;
        var sawGuardRelease = false;
        for (var i = 0; i < 2000; i++)
        {
            var e = a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q);
            if ((e & TickEvents.GoalChanged) != 0)
            {
                goalChanges++;
                Assert.Equal(0, a.GoalIndex);
            }

            if (a.Drive.Pain >= 0.35)
            {
                Assert.True(a.Drive.PainGuarding);
                if (i >= 10)
                {
                    Assert.Equal(0, a.GoalIndex);
                }
            }
            else
            {
                Assert.False(a.Drive.PainGuarding);
                sawGuardRelease = true;
                break;
            }
        }

        Assert.Equal(1, goalChanges);
        Assert.True(sawGuardRelease);

        // After release, a new pain spike can enter pain-thrash again.
        for (var i = 0; i < 300 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        Assert.Equal(1, a.GoalIndex);
    }

    [Fact]
    public void Latch_clears_on_will_broken_and_resumes_thrashing()
    {
        var drive = new DriveParameters { ResolveDrainPain = 5.0, ResolveDrainArousal = 5.0 };
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), drive, GuardedThrashBrain());
        var s = new float[2];
        var q = new Quat[2];
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };

        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        Assert.True(a.Drive.PainGuarding);

        // Keep stimulus until Will breaks; PainGuarding must clear and Actor must resume pain-thrash despite movementPain > 0.
        for (var i = 0; i < 500 && !a.Drive.WillBroken; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        }

        Assert.True(a.Drive.WillBroken);
        Assert.False(a.Drive.PainGuarding);

        for (var i = 0; i < 20; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        }

        Assert.Equal(1, a.GoalIndex);
        Assert.False(a.Drive.PainGuarding);
    }

    [Fact]
    public void Latch_clears_when_will_drops_to_or_below_guard_min_will()
    {
        var p = MakeAnalgesiaPhysiology(out _, out var dim, out _);
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain(), physiology: p);
        var s = new float[2];
        var q = new Quat[2];
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };

        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        Assert.True(a.Drive.PainGuarding);
        for (var i = 0; i < 15; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        Assert.Equal(0, a.GoalIndex);
        Assert.True(a.Drive.PainGuarding);

        // Drop Consciousness by 0.71 -> 0.29 <= GuardMinWill (0.30) while WillBroken is still false.
        Assert.True(p.Afflict(dim, 0, PhysioFixtures.BrainLayer, 1));
        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        Assert.False(a.Drive.WillBroken);
        Assert.True(a.Drive.Will <= 0.30, $"Expected Will <= 0.30, got {a.Drive.Will}");
        Assert.False(a.Drive.PainGuarding);

        for (var i = 0; i < 15; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        }

        Assert.Equal(1, a.GoalIndex);
        Assert.False(a.Drive.PainGuarding);
    }

    [Fact]
    public void Latch_clears_on_death()
    {
        var p = MakeAnalgesiaPhysiology(out _, out _, out var lethal);
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain(), physiology: p);
        var s = new float[2];
        var q = new Quat[2];
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };

        for (var i = 0; i < 200 && a.GoalIndex != 1; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        Assert.True(a.Drive.PainGuarding);

        Assert.True(p.Afflict(lethal, 0, PhysioFixtures.Heart, 10));
        var e = a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q);
        Assert.Equal(TickEvents.Died, e);
        Assert.False(a.Drive.PainGuarding);
    }

    [Fact]
    public void Validation_refuses_invalid_guard_min_will_and_movement_pain()
    {
        Assert.Throws<ArgumentException>(() => new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters { GuardMinWill = -0.01 }, GuardedThrashBrain()));
        Assert.Throws<ArgumentException>(() => new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters { GuardMinWill = 1.01 }, GuardedThrashBrain()));
        Assert.Throws<ArgumentException>(() => new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters { GuardMinWill = double.NaN }, GuardedThrashBrain()));

        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain());
        var s = new float[2];
        var q = new Quat[2];
        Assert.Throws<ArgumentException>(() => a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: -0.01));
        Assert.Throws<ArgumentException>(() => a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: double.NaN));
        Assert.Throws<ArgumentException>(() => a.Tick(NoPoint, NoPoint, NoPoint, NoBoxes, s, q, movementPain: double.PositiveInfinity));
    }

    [Fact]
    public void Steady_state_tick_with_pain_guarding_allocates_nothing()
    {
        var a = new Actor(0.01, 1, new NerveParameters(), new WithdrawalParameters(), new DriveParameters(), GuardedThrashBrain());
        var s = new float[2];
        var q = new Quat[2];
        var hotBox = new[] { new BoxStimulus(0f, 0f, 0f, 1f, 1f, 1f) { Intensity = 1.0 } };

        for (var i = 0; i < 200; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q);
        }

        a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            a.Tick(NoPoint, NoPoint, NoPoint, hotBox, s, q, movementPain: 0.1);
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
