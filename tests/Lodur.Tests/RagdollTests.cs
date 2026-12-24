using Lodur;
using Lodur.Body.Ymir;
using Ymir.Box3D;

namespace Lodur.Tests;

public sealed class RagdollTests
{
    private const float StandingHead = 1.74f;

    [Theory]
    [InlineData(1ul)]
    [InlineData(2ul)]
    [InlineData(3ul)]
    public void A_ragdoll_with_full_strength_stands_through_a_shove(ulong seed)
    {
        using var s = new RagdollScenario(seed);
        s.Run(1.5f);
        Assert.InRange(s.HeadHeight, StandingHead - 0.1f, StandingHead + 0.05f);
        Assert.True(s.PelvisHeight > 1.05f);
        var (linear, angular) = s.MaxSpeeds();
        Assert.True(linear < 0.6f && angular < 1.0f, $"settled upright: {linear} m/s, {angular} rad/s");
    }

    /// <summary>The trunk is at rest; extremities may still rock a little (a head resting on an arm chatters at a few rad/s for seconds).</summary>
    private static void AssertResting(RagdollScenario s, string label)
    {
        foreach (var (limb, name) in new[] { (s.Plan.PartIndex("Pelvis"), "Pelvis"), (s.Plan.PartIndex("Torso"), "Torso") })
        {
            var (linear, angular) = s.Speeds(limb);
            Assert.True(linear < 0.05f && angular < 0.2f, $"{label}: {name} at {linear} m/s, {angular} rad/s");
        }
        var (maxLinear, maxAngular) = s.MaxSpeeds();
        Assert.True(maxLinear < 0.6f && maxAngular < 6f, $"{label}: an extremity still moves at {maxLinear} m/s, {maxAngular} rad/s");
        Assert.True(s.HeadHeight < 0.4f && s.PelvisHeight < 0.3f, $"{label}: lying down");
        var v = s.World.View;
        for (var i = 1; i < v.Count; i++)
        {
            Assert.True(v.PositionY[i] > 0f && float.IsFinite(v.PositionY[i]), $"{label}: body {i} above the ground");
        }
    }

    [Theory]
    [InlineData(1ul)]
    [InlineData(2ul)]
    [InlineData(3ul)]
    public void Without_strength_the_same_ragdoll_falls_and_comes_to_rest(ulong seed)
    {
        using var s = new RagdollScenario(seed);
        Array.Clear(s.Strength);
        s.Run(1.0f);
        Assert.True(s.HeadHeight < 0.6f, $"limp joints cannot hold it up: head at {s.HeadHeight}");
        s.Run(5.0f);
        AssertResting(s, $"seed {seed}");
    }

    [Fact]
    public void Stand_then_go_limp_falls_from_height_and_rests()
    {
        using var s = new RagdollScenario(seed: 7);
        s.Run(1.5f);
        Assert.True(s.HeadHeight > 1.6f);
        Array.Clear(s.Strength); // will gives out: the caller's array is the only thing that changed
        s.Run(1.0f);
        Assert.True(s.HeadHeight < 1.0f, $"falling after strength drops: head at {s.HeadHeight}");
        s.Run(5.0f);
        AssertResting(s, "after standing");
    }

    [Fact]
    public void Strength_is_per_muscle_zeroing_one_knee_changes_that_knee_and_not_the_other_arrays_entries()
    {
        static (float Left, float Right) Knees(float leftStrength)
        {
            using var s = new RagdollScenario(seed: 1);
            // Both knees are told to flex 0.5 rad about their hinge (the joint frame's z axis).
            s.Target[s.Plan.JointIndex("Knee", Side.Left)] = Quat.FromAxisAngle(0f, 0f, 1f, 0.5f);
            s.Target[s.Plan.JointIndex("Knee", Side.Right)] = Quat.FromAxisAngle(0f, 0f, 1f, 0.5f);
            s.Strength[s.Plan.JointIndex("Knee", Side.Left)] = leftStrength; // a caller-owned element, written in place
            s.Run(0.5f);
            var v = s.World.View;
            return (v.JointAngle[s.Ragdoll.JointLane(s.Plan.JointIndex("Knee", Side.Left))], v.JointAngle[s.Ragdoll.JointLane(s.Plan.JointIndex("Knee", Side.Right))]);
        }

        var (strongL, strongR) = Knees(1f);
        var (limpL, limpR) = Knees(0f);
        Assert.InRange(strongL, 0.35f, 1.2f);               // both follow the target, plus the sag of the body's weight
        Assert.True(MathF.Abs(strongL - strongR) < 0.15f, $"symmetric when both are strong: {strongL} {strongR}");
        Assert.True(MathF.Abs(limpL - limpR) > 0.3f, $"the limp knee no longer tracks: left {limpL}, right {limpR}");
    }

    [Fact]
    public void Same_seed_gives_the_same_state_hash_at_every_checkpoint_and_other_seeds_differ()
    {
        static List<ulong> Hashes(ulong seed, int strengthElementToFlip = -1)
        {
            using var s = new RagdollScenario(seed);
            if (strengthElementToFlip >= 0) s.Strength[strengthElementToFlip] = 0.5f;
            var hashes = new List<ulong>();
            for (var i = 0; i < 6; i++) { s.Run(0.5f); hashes.Add(s.StateHash()); }
            Array.Clear(s.Strength); // stand, then fall
            for (var i = 0; i < 8; i++) { s.Run(0.5f); hashes.Add(s.StateHash()); }
            return hashes;
        }

        var a = Hashes(42);
        Assert.Equal(a, Hashes(42));
        Assert.Equal(a.Count, a.Distinct().Count()); // the hash moves every checkpoint: the ragdoll is not frozen
        Assert.NotEqual(a[0], Hashes(43)[0]);        // the seed matters
        Assert.NotEqual(a[0], Hashes(42, BodyPlans.Humanoid().JointIndex("Hip", Side.Left))[0]); // and so does one strength element
    }

    [Fact]
    public void Muscle_torques_are_equal_and_opposite_on_parent_and_child()
    {
        using var s = new RagdollScenario(seed: 1);
        var v = s.World.View;
        v.TorqueX.Clear(); v.TorqueY.Clear(); v.TorqueZ.Clear(); // drop the shove
        Array.Clear(s.Strength);
        s.Strength[s.Plan.JointIndex("Elbow", Side.Left)] = 1f;
        s.Strength[s.Plan.JointIndex("Hip", Side.Right)] = 1f;
        s.Target[s.Plan.JointIndex("Elbow", Side.Left)] = Quat.FromAxisAngle(0f, 0f, 1f, -0.5f);
        s.Target[s.Plan.JointIndex("Hip", Side.Right)] = Quat.FromAxisAngle(1f, 0f, 0f, 0.4f);
        s.Ragdoll.Drive(s.Strength, s.Target);

        float sx = 0f, sy = 0f, sz = 0f;
        for (var i = 0; i < v.Count; i++) { sx += v.TorqueX[i]; sy += v.TorqueY[i]; sz += v.TorqueZ[i]; }
        Assert.Equal(0f, sx, 1e-3f); Assert.Equal(0f, sy, 1e-3f); Assert.Equal(0f, sz, 1e-3f);

        // Only the four bodies of those two joints were touched, and the elbow child got the hinge torque.
        var touched = Enumerable.Range(0, v.Count).Where(i => v.TorqueX[i] != 0f || v.TorqueY[i] != 0f || v.TorqueZ[i] != 0f).ToHashSet();
        Assert.Equal(new HashSet<int>
        {
            s.Ragdoll.BodyLane(s.Plan.PartIndex("UpperArm", Side.Left)), s.Ragdoll.BodyLane(s.Plan.PartIndex("LowerArm", Side.Left)),
            s.Ragdoll.BodyLane(s.Plan.PartIndex("Pelvis")), s.Ragdoll.BodyLane(s.Plan.PartIndex("Thigh", Side.Right)),
        }, touched);
        Assert.NotEqual(0f, v.TorqueX[s.Ragdoll.BodyLane(s.Plan.PartIndex("LowerArm", Side.Left))]);
    }

    private static float TorqueNorm(RagdollScenario s, int part)
    {
        var v = s.World.View;
        var i = s.Ragdoll.BodyLane(part);
        return MathF.Sqrt(v.TorqueX[i] * v.TorqueX[i] + v.TorqueY[i] * v.TorqueY[i] + v.TorqueZ[i] * v.TorqueZ[i]);
    }

    private static void ClearTorques(RagdollScenario s)
    {
        var v = s.World.View;
        v.TorqueX.Clear(); v.TorqueY.Clear(); v.TorqueZ.Clear();
    }

    [Fact]
    public void A_fractional_strength_scales_the_written_torque_linearly()
    {
        using var s = new RagdollScenario(seed: 1);
        Array.Clear(s.Strength);
        s.Target[s.Plan.JointIndex("Hip", Side.Left)] = Quat.FromAxisAngle(1f, 0f, 0f, 0.3f);
        ClearTorques(s);
        s.Strength[s.Plan.JointIndex("Hip", Side.Left)] = 1f;
        s.Ragdoll.Drive(s.Strength, s.Target);
        var full = TorqueNorm(s, s.Plan.PartIndex("Thigh", Side.Left));
        ClearTorques(s);
        s.Strength[s.Plan.JointIndex("Hip", Side.Left)] = 0.25f;
        s.Ragdoll.Drive(s.Strength, s.Target);
        Assert.True(full > 1f);
        Assert.Equal(full * 0.25f, TorqueNorm(s, s.Plan.PartIndex("Thigh", Side.Left)), full * 1e-3f);
    }

    [Fact]
    public void A_hinge_takes_torque_about_its_own_axis_only_and_a_ball_joint_takes_any()
    {
        // The gravity feedforward is the same under either target, so what differs is the PD term alone: the hinge turns what it can (its target's off-axis part changes nothing,
        // bit for bit) and the ball joint takes the swing it is told.
        using var s = new RagdollScenario(seed: 1);
        Array.Clear(s.Strength);
        var elbow = s.Plan.JointIndex("Elbow", Side.Left);
        var hip = s.Plan.JointIndex("Hip", Side.Left);
        var forearm = s.Plan.PartIndex("LowerArm", Side.Left);
        var thigh = s.Plan.PartIndex("Thigh", Side.Left);
        s.Strength[elbow] = 1f;
        s.Strength[hip] = 1f;
        (float X, float Y, float Z) Torque(int part) { var v = s.World.View; var i = s.Ragdoll.BodyLane(part); return (v.TorqueX[i], v.TorqueY[i], v.TorqueZ[i]); }

        s.Target[elbow] = Quat.Identity;
        s.Target[hip] = Quat.Identity;
        ClearTorques(s);
        s.Ragdoll.Drive(s.Strength, s.Target);
        var straightForearm = Torque(forearm);
        var straightThigh = Torque(thigh);

        var offAxis = Quat.FromAxisAngle(1f, 0f, 0f, 0.3f); // about the joint frame's x: not the hinge axis (z)
        s.Target[elbow] = offAxis;
        s.Target[hip] = offAxis;
        ClearTorques(s);
        s.Ragdoll.Drive(s.Strength, s.Target);
        Assert.Equal(straightForearm, Torque(forearm)); // the hinge ignores what it cannot turn
        var t = Torque(thigh);
        var change = MathF.Sqrt((t.X - straightThigh.X) * (t.X - straightThigh.X) + (t.Y - straightThigh.Y) * (t.Y - straightThigh.Y) + (t.Z - straightThigh.Z) * (t.Z - straightThigh.Z));
        Assert.True(change > 1f, $"the ball joint's thigh torque moved {change} N m"); // the ball joint does not
    }

    [Fact]
    public void The_gravity_feedforward_on_a_hinge_acts_about_its_axis_only()
    {
        // A forearm held out of the vertical (shoulder raised, elbow bent, everything at full strength for 1 s), then only the elbow strong: the load's torque about the elbow
        // is not zero there, and what the forearm gets is along the elbow's axis, though the load's own torque is not (the hinge has twist gains only).
        using var s = new RagdollScenario(seed: 1);
        var shoulder = s.Plan.JointIndex("Shoulder", Side.Left);
        var elbow = s.Plan.JointIndex("Elbow", Side.Left);
        s.Target[shoulder] = Quat.FromAxisAngle(1f, 0f, 0f, -1.2f);
        s.Target[elbow] = Quat.FromAxisAngle(0f, 0f, 1f, 0.8f);
        s.Run(1f);
        var forearm = s.Plan.PartIndex("LowerArm", Side.Left);
        Array.Clear(s.Strength);
        ClearTorques(s);
        s.Ragdoll.Drive(s.Strength, s.Target);
        var v = s.World.View;
        var i = s.Ragdoll.BodyLane(forearm);
        var (x0, y0, z0) = (v.TorqueX[i], v.TorqueY[i], v.TorqueZ[i]); // the wrist's and the elbow's tissue damping alone, which the difference below removes
        s.Strength[elbow] = 1f;
        ClearTorques(s);
        s.Ragdoll.Drive(s.Strength, s.Target);
        var (dx, dy, dz) = (v.TorqueX[i] - x0, v.TorqueY[i] - y0, v.TorqueZ[i] - z0);
        var j = s.Ragdoll.JointLane(elbow);
        new Quat(v.JointFrameX[j], v.JointFrameY[j], v.JointFrameZ[j], v.JointFrameW[j]).Rotate(0f, 0f, 1f, out var ax, out var ay, out var az);
        var total = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        var along = dx * ax + dy * ay + dz * az;
        Assert.True(total > 0.5f, $"the held-out forearm gets {total} N m");
        Assert.True(MathF.Abs(along) > total * 0.99999f, $"{total} N m on the forearm, {along} of it along the elbow axis");
    }

    /// <summary>
    /// Zero gravity: Drive writes the PD torque and nothing else (the feedforward is skipped), so the 2 s state hash of a free ragdoll, seeds 1-3, is the one recorded at
    /// origin/main e47e3d3, before the gravity feedforward. Goldens move only where a ruling says; this one pins that the feedforward is zero where gravity is.
    /// </summary>
    [Fact]
    public void A_zero_gravity_world_replays_the_hash_recorded_before_the_gravity_feedforward()
    {
        var recorded = new ulong[] { 4596821165163159072ul, 2187121869401780341ul, 2995211072229544614ul };
        var got = new ulong[3];
        for (var k = 0; k < 3; k++)
        {
            using var s = new RagdollScenario((ulong)(k + 1), gravityY: 0f);
            s.Run(2f);
            got[k] = s.StateHash();
        }

        Assert.True(recorded.SequenceEqual(got), string.Join(", ", got));
    }

    [Fact]
    public void Driving_a_tick_allocates_nothing()
    {
        using var s = new RagdollScenario(seed: 1);
        s.Ragdoll.Drive(s.Strength, s.Target); // warm
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) s.Ragdoll.Drive(s.Strength, s.Target);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void The_world_carries_the_limb_tree_and_the_arrays_must_have_one_entry_per_muscle()
    {
        using var s = new RagdollScenario(seed: 1);
        var v = s.World.View;
        var r = s.Ragdoll;
        Assert.Equal(-1, v.Parent[r.BodyLane(s.Plan.PartIndex("Pelvis"))]);
        Assert.Equal(r.BodyLane(s.Plan.PartIndex("Pelvis")), v.Parent[r.BodyLane(s.Plan.PartIndex("Torso"))]);
        Assert.Equal(r.BodyLane(s.Plan.PartIndex("Thigh", Side.Left)), v.Parent[r.BodyLane(s.Plan.PartIndex("Shin", Side.Left))]);
        Assert.Equal(r.BodyLane(s.Plan.PartIndex("Shin", Side.Right)), v.Parent[r.BodyLane(s.Plan.PartIndex("Foot", Side.Right))]);
        Assert.Equal(s.Plan.PartIndex("LowerArm", Side.Right), v.Limb[r.BodyLane(s.Plan.PartIndex("LowerArm", Side.Right))]);
        Assert.Equal((uint)Box3DSoaKind.Capsule, v.Kind[r.BodyLane(s.Plan.PartIndex("Thigh", Side.Left))]);
        Assert.Equal((uint)Box3DSoaKind.Box, v.Kind[r.BodyLane(s.Plan.PartIndex("Torso"))]);
        Assert.Equal((uint)Box3DSoaKind.Sphere, v.Kind[r.BodyLane(s.Plan.PartIndex("Head"))]);
        Assert.Equal(s.Plan.Joints.Count, v.JointCount);
        Assert.Throws<ArgumentException>(() => r.Drive(new float[3], s.Target));
        Assert.Throws<ArgumentException>(() => r.Drive(s.Strength, new Quat[3]));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining | System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static long AllocatedByDriving(Ragdoll r, float[] s, Quat[] q, int n)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < n; i++) r.Drive(s, q);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void JointHandle_carries_live_generation_and_SetJointThresholds_reports_overloads_without_severing()
    {
        using var s = new RagdollScenario(seed: 1);
        var v = s.World.View;
        for (var j = 0; j < s.Plan.Joints.Count; j++)
        {
            var handle = s.Ragdoll.JointHandle(j);
            Assert.Equal(s.Ragdoll.JointLane(j), handle.Lane);
            Assert.Equal(v.JointGeneration[handle.Lane], handle.Generation);
            Assert.False(s.Ragdoll.IsSevered(j));
        }

        var elbow = s.Plan.JointIndex("Elbow", Side.Left);
        var elbowHandle = s.Ragdoll.JointHandle(elbow);
        s.Ragdoll.SetJointThresholds(elbow, 0.001f, 0.001f);
        s.Target[elbow] = Quat.FromAxisAngle(0f, 0f, 1f, -0.8f);
        s.Ragdoll.Drive(s.Strength, s.Target);
        s.World.Step(RagdollScenario.Dt, 4);

        var overloaded = false;
        foreach (var o in s.World.Facts.Overloads)
        {
            if (o.JointLane == elbowHandle.Lane && o.JointGeneration == elbowHandle.Generation) overloaded = true;
        }
        Assert.True(overloaded, "SetJointThresholds did not emit an overload fact for the elbow");
        Assert.False(s.Ragdoll.IsSevered(elbow));
        Assert.NotEqual((uint)Box3DSoaJointKind.Removed, v.JointKind[elbowHandle.Lane]);
    }

    [Fact]
    public void SeverJoint_is_idempotent_skips_SetJointThresholds_and_Drive_runs_120_ticks_with_zero_allocations()
    {
        using var s = new RagdollScenario(seed: 1);
        var elbow = s.Plan.JointIndex("Elbow", Side.Left);
        var lane = s.Ragdoll.JointLane(elbow);

        Assert.True(s.Ragdoll.SeverJoint(elbow));
        Assert.True(s.Ragdoll.IsSevered(elbow));
        Assert.False(s.Ragdoll.SeverJoint(elbow)); // idempotent
        s.Ragdoll.SetJointThresholds(elbow, 1f, 1f); // early return on severed joint

        s.Run(1.0f); // 120 post-sever ticks, 0 throws
        Assert.Equal(-1, s.World.View.JointBodyA[lane]);
        Assert.Equal(-1, s.World.View.JointBodyB[lane]);

        s.Ragdoll.Drive(s.Strength, s.Target); // warm
        Assert.Equal(0L, AllocatedByDriving(s.Ragdoll, s.Strength, s.Target, 1000));
    }

    [Fact]
    public void Gravity_feedforward_excludes_severed_distal_mass_and_handles_disconnected_touches()
    {
        // Part 1: UpperArm (Shoulder) feedforward excludes detached LowerArm+Hand mass when Elbow severs.
        using (var s = new RagdollScenario(seed: 1))
        {
            var shoulder = s.Plan.JointIndex("Shoulder", Side.Left);
            var elbow = s.Plan.JointIndex("Elbow", Side.Left);
            var upperArm = s.Plan.PartIndex("UpperArm", Side.Left);
            s.Target[shoulder] = Quat.FromAxisAngle(1f, 0f, 0f, -1.2f);
            s.Run(1.0f);

            Array.Clear(s.Strength);
            s.Strength[shoulder] = 1f;
            var v = s.World.View;
            var ua = s.Ragdoll.BodyLane(upperArm);

            ClearTorques(s);
            s.Ragdoll.Drive(s.Strength, s.Target);
            var (bx, by, bz) = (v.TorqueX[ua], v.TorqueY[ua], v.TorqueZ[ua]);

            Assert.True(s.Ragdoll.SeverJoint(elbow));
            ClearTorques(s);
            s.Ragdoll.Drive(s.Strength, s.Target);
            var (ax, ay, az) = (v.TorqueX[ua], v.TorqueY[ua], v.TorqueZ[ua]);

            var beforeNorm = MathF.Sqrt(bx * bx + by * by + bz * bz);
            var afterNorm = MathF.Sqrt(ax * ax + ay * ay + az * az);
            var deltaNorm = MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay) + (bz - az) * (bz - az));
            Assert.True(deltaNorm > 0.5f, $"severing Elbow barely changed Shoulder torque: delta {deltaNorm}");
            Assert.True(afterNorm < beforeNorm, $"after {afterNorm} was not less than before {beforeNorm}");
        }

        // Part 2: Disconnected-component touch resolves to -1 (external support), while intra-component touch resolves to the component ancestor.
        PartDef Box(string label, (float X, float Y, float Z) pos, (float X, float Y, float Z) size) =>
            new(label, Side.Center, PartShape.Box, size, pos, Quat.Identity, 1000f, 0.8f, 0f);
        var gains = new MuscleGains(50f, 1f, 50f, 1f);
        var armPlan = new BodyPlan(
            new[]
            {
                Box("Pelvis", (0f, 1f, 0f), (0.1f, 0.1f, 0.1f)),
                Box("UpperArm", (0.25f, 1f, 0f), (0.1f, 0.05f, 0.05f)),
                Box("LowerArm", (0.45f, 1f, 0f), (0.1f, 0.05f, 0.05f)),
                Box("Palm", (0.65f, 1f, 0f), (0.08f, 0.05f, 0.05f)),
                // Placed touching LowerArm (x=0.45) with no direct joint between Fingers and LowerArm.
                Box("Fingers", (0.45f, 1.05f, 0f), (0.06f, 0.04f, 0.04f)),
            },
            new[]
            {
                new JointDef("Shoulder", Side.Left, JointKind.Spherical, 0, 1, (0.15f, 1f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
                new JointDef("Elbow", Side.Left, JointKind.Spherical, 1, 2, (0.35f, 1f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
                new JointDef("Wrist", Side.Left, JointKind.Spherical, 2, 3, (0.55f, 1f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
                new JointDef("Fingers", Side.Left, JointKind.Spherical, 3, 4, (0.55f, 1.05f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
            },
            Array.Empty<SensePointDef>());

        // Case A: Sever Shoulder -> detached arm [UpperArm -> LowerArm -> Palm -> Fingers]. Fingers touches LowerArm (intra-component):
        // CommonAncestor(Fingers, LowerArm) == LowerArm, so Elbow feedforward still carries LowerArm+Palm+Fingers.
        using (var w = new Box3DSoaWorld(capacity: 5, gravityY: -10f, jointCapacity: 4))
        {
            var r = Ragdoll.Build(w, armPlan, (0f, 0f), 100);
            var str = new float[4];
            var tgt = new Quat[4];
            Array.Fill(tgt, Quat.Identity);
            Assert.True(r.SeverJoint(0)); // Shoulder
            w.Step(RagdollScenario.Dt, 4);
            var touched = false;
            foreach (var t in w.Facts.Touching)
            {
                if ((t.LaneA == r.BodyLane(4) && t.LaneB == r.BodyLane(2)) || (t.LaneA == r.BodyLane(2) && t.LaneB == r.BodyLane(4))) touched = true;
            }
            Assert.True(touched, "Fingers and LowerArm did not touch");

            str[1] = 1f; // Elbow only
            w.View.TorqueX.Clear(); w.View.TorqueY.Clear(); w.View.TorqueZ.Clear();
            r.Drive(str, tgt);
            var la = r.BodyLane(2);
            var elbowTorque = MathF.Sqrt(w.View.TorqueX[la] * w.View.TorqueX[la] + w.View.TorqueY[la] * w.View.TorqueY[la] + w.View.TorqueZ[la] * w.View.TorqueZ[la]);
            Assert.True(elbowTorque > 0.1f, $"intra-component touch zeroed Elbow feedforward: {elbowTorque}");
        }

        // Case B: Cross-component touch: Fingers sits inside UpperArm across a severed Elbow, so Fingers touching UpperArm returns -1 (external support)
        // and drops UpperArm's gravity feedforward to 0 (identical to zero-gravity PD torque at Shoulder).
        var crossPlan = new BodyPlan(
            new[]
            {
                Box("Pelvis", (0f, 1f, 0f), (0.1f, 0.1f, 0.1f)),
                Box("UpperArm", (0.25f, 1f, 0f), (0.1f, 0.05f, 0.05f)),
                Box("LowerArm", (0.50f, 1f, 0f), (0.1f, 0.05f, 0.05f)), // gap from UpperArm so only Palm overlaps UpperArm
                Box("Palm", (0.25f, 1.05f, 0f), (0.06f, 0.04f, 0.04f)), // overlaps UpperArm across Elbow
            },
            new[]
            {
                new JointDef("Shoulder", Side.Left, JointKind.Spherical, 0, 1, (0.15f, 1f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
                new JointDef("Elbow", Side.Left, JointKind.Spherical, 1, 2, (0.375f, 1f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
                new JointDef("Wrist", Side.Left, JointKind.Spherical, 2, 3, (0.375f, 1.05f, 0f), (0f, 1f, 0f), -1f, 1f, 1f, gains),
            },
            Array.Empty<SensePointDef>());

        using (var wg = new Box3DSoaWorld(capacity: 4, gravityY: -10f, jointCapacity: 3))
        using (var wz = new Box3DSoaWorld(capacity: 4, gravityY: 0f, jointCapacity: 3))
        using (var wNoTouch = new Box3DSoaWorld(capacity: 3, gravityY: -10f, jointCapacity: 2))
        {
            var rg = Ragdoll.Build(wg, crossPlan, (0f, 0f), 200);
            var rz = Ragdoll.Build(wz, crossPlan, (0f, 0f), 200);
            var freePlan = new BodyPlan(
                crossPlan.Parts.Take(3).ToArray(),
                crossPlan.Joints.Take(2).ToArray(),
                Array.Empty<SensePointDef>());
            var rFree = Ragdoll.Build(wNoTouch, freePlan, (0f, 0f), 300);

            Assert.True(rg.SeverJoint(1)); // Elbow
            Assert.True(rz.SeverJoint(1));
            Assert.True(rFree.SeverJoint(1));
            wg.Step(RagdollScenario.Dt, 4);
            wz.Step(RagdollScenario.Dt, 4);
            wNoTouch.Step(RagdollScenario.Dt, 4);

            var touched = false;
            foreach (var t in wg.Facts.Touching)
            {
                if ((t.LaneA == rg.BodyLane(3) && t.LaneB == rg.BodyLane(1)) || (t.LaneA == rg.BodyLane(1) && t.LaneB == rg.BodyLane(3))) touched = true;
            }
            Assert.True(touched, "Palm and UpperArm did not touch across severed Elbow");

            var str = new float[] { 1f, 0f, 0f };
            var tgt = new Quat[] { Quat.Identity, Quat.Identity, Quat.Identity };
            wg.View.TorqueX.Clear(); wg.View.TorqueY.Clear(); wg.View.TorqueZ.Clear();
            wz.View.TorqueX.Clear(); wz.View.TorqueY.Clear(); wz.View.TorqueZ.Clear();
            wNoTouch.View.TorqueX.Clear(); wNoTouch.View.TorqueY.Clear(); wNoTouch.View.TorqueZ.Clear();
            rg.Drive(str, tgt);
            rz.Drive(str, tgt);
            rFree.Drive(str.AsSpan(0, 2), tgt.AsSpan(0, 2));

            var ug = rg.BodyLane(1);
            var uz = rz.BodyLane(1);
            var uf = rFree.BodyLane(1);
            var diffNorm = MathF.Sqrt(
                (wg.View.TorqueX[ug] - wz.View.TorqueX[uz]) * (wg.View.TorqueX[ug] - wz.View.TorqueX[uz]) +
                (wg.View.TorqueY[ug] - wz.View.TorqueY[uz]) * (wg.View.TorqueY[ug] - wz.View.TorqueY[uz]) +
                (wg.View.TorqueZ[ug] - wz.View.TorqueZ[uz]) * (wg.View.TorqueZ[ug] - wz.View.TorqueZ[uz]));
            var freeNorm = MathF.Sqrt(
                wNoTouch.View.TorqueX[uf] * wNoTouch.View.TorqueX[uf] +
                wNoTouch.View.TorqueY[uf] * wNoTouch.View.TorqueY[uf] +
                wNoTouch.View.TorqueZ[uf] * wNoTouch.View.TorqueZ[uf]);
            Assert.True(freeNorm > 0.1f, $"unsupported UpperArm should have nonzero gravity feedforward: {freeNorm}");
            Assert.True(diffNorm < 0.02f, $"cross-component touch did not zero UpperArm feedforward (diff={diffNorm}, free={freeNorm})");
        }
    }
}
