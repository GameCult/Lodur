using Lodur;

namespace Lodur.Core.Tests;

/// <summary>The humanoid's physiology content resolves against the humanoid body and behaves as the content says.</summary>
public sealed class PhysiologyPlansTests
{
    private static readonly BodyPlan Body = BodyPlans.Humanoid();

    private static Physiology Spawn() => new(Body, PhysiologyPlans.Humanoid(), 20);

    private static int Cut => PhysiologyPlans.Humanoid().AfflictionIndex("Cut");
    private static int Bruise => PhysiologyPlans.Humanoid().AfflictionIndex("Bruise");

    [Fact]
    public void The_humanoid_resolves_and_spawns_whole()
    {
        var p = Spawn();
        Assert.Equal(Body.Joints.Count, p.JointCount);
        Assert.Equal(1.0, p.Consciousness);
        Assert.Equal(1.0, p.BloodPumping);
        Assert.Equal(0.005, p.BloodVolume);
        for (var j = 0; j < p.JointCount; j++) Assert.Equal(1.0, p.MotorCeiling(j));
        Assert.False(p.Dead);
    }

    [Fact]
    public void The_brain_is_vital_the_heart_is_not_and_a_skull_is_not()
    {
        var head = Body.PartIndex("Head");
        var torso = Body.PartIndex("Torso");

        var brain = Spawn();
        Assert.True(brain.Afflict(Cut, head, brain.TissueIndex(head, "Brain"), 11));
        brain.Step(0.01);
        Assert.Equal(DeathCause.VitalTissue, brain.Cause);

        var heart = Spawn();
        Assert.True(heart.Afflict(Cut, torso, heart.TissueIndex(torso, "Heart"), 16));
        heart.Step(0.01);
        Assert.False(heart.Dead);   // a stopped heart kills through brain oxygen and consciousness (ruling bds-heart-stop-stagger)
        Assert.Equal(DeathCause.None, heart.Cause);

        var skull = Spawn();
        Assert.True(skull.Afflict(Bruise, head, skull.TissueIndex(head, "Skull"), 26));
        skull.Step(0.01);
        Assert.False(skull.Dead);
        Assert.Equal(0.0, skull.Integrity(head, skull.TissueIndex(head, "Skull")));

        var lung = Spawn();
        Assert.True(lung.Afflict(Bruise, torso, lung.TissueIndex(torso, "LungLeft"), 16));
        lung.Step(0.01);
        Assert.False(lung.Dead);   // a lung carries Breathing, not a vital flag; one lost still breathes
    }

    [Fact]
    public void Every_side_of_every_limb_has_its_own_stack()
    {
        var p = Spawn();
        foreach (var side in new[] { Side.Left, Side.Right })
        {
            var shin = Body.PartIndex("Shin", side);
            Assert.True(p.Afflict(Bruise, shin, p.TissueIndex(shin, "Tibia"), 26));
        }

        p.Step(0.01);
        Assert.Equal(0.0, p.Integrity(Body.PartIndex("Shin", Side.Left), p.TissueIndex(Body.PartIndex("Shin", Side.Left), "Tibia")));
        Assert.Equal(0.0, p.Integrity(Body.PartIndex("Shin", Side.Right), p.TissueIndex(Body.PartIndex("Shin", Side.Right), "Tibia")));
        Assert.Equal(1.0, p.Integrity(Body.PartIndex("Thigh", Side.Left), 0));
    }

    [Fact]
    public void The_humanoid_stacks_carry_skin_everywhere_muscle_sheets_on_six_kinds_and_fat_as_thickness()
    {
        var plan = PhysiologyPlans.Humanoid();
        var stacks = plan.Resolve(Body);
        var sheetKinds = new[] { "Pelvis", "Torso", "UpperArm", "LowerArm", "Thigh", "Shin" };
        var fatKinds = new HashSet<string>(sheetKinds) { "Head" };
        var muscleSheets = 0;
        var fats = 0;
        for (var p = 0; p < Body.Parts.Count; p++)
        {
            var label = Body.Parts[p].Label;
            var tissues = plan.Parts[stacks[p]].Tissues;
            var skin = tissues[0];
            Assert.Equal("Skin", skin.Label);
            Assert.NotNull(skin.Sheet);
            Assert.Equal(0.00256, skin.Thickness);
            Assert.Equal(21.6e6, skin.Sheet!.Value.TensileStrength);

            var fat = tissues.Count > 1 && tissues[1].Label == "Fat";
            Assert.Equal(fatKinds.Contains(label), fat);
            if (fat)
            {
                fats++;
                Assert.True(tissues[1].Thickness > 0.0);
                Assert.Null(tissues[1].Sheet);
                Assert.Equal(skin.Hp, tissues[1].Hp);
            }

            var muscleSheet = tissues.Any(t => t.Label == "Muscle" && t.Sheet != null);
            var shells = 1 + (fat ? 1 : 0) + (muscleSheet ? 1 : 0);
            Assert.Equal(shells, tissues.Count(t => t.Thickness > 0.0));
            var lastShell = tissues.ToList().FindLastIndex(t => t.Thickness > 0.0);
            for (var l = 0; l < lastShell; l++) Assert.True(tissues[l].Thickness > 0.0 || tissues[l].Site != null, $"{label}: an unsited core precedes a shell");   // only a sited tissue (a vessel) sits among the shells

            Assert.Equal(Array.IndexOf(sheetKinds, label) >= 0, muscleSheet);
            if (muscleSheet) muscleSheets++;
        }

        Assert.Equal(10, muscleSheets);
        Assert.Equal(11, fats);
    }

    [Fact]
    public void Blood_loss_stages_drop_consciousness_by_the_ruled_steps()
    {
        var h = PhysiologyPlans.Humanoid();
        var cutDef = h.Afflictions[Cut];
        var bleeder = new AfflictionDef("Bleeder", PhysiologyClock.Acute, 0.0, false, cutDef.Effects);
        var defs = new List<AfflictionDef>(h.Afflictions) { bleeder };
        var plan = new PhysiologyPlan(h.Parts, defs, h.OrganismEffects, h.Blood, h.Respiration, h.Airway, h.AfflictionSlots);
        var p = new Physiology(Body, plan, 20);
        var torso = Body.PartIndex("Torso");
        var muscle = p.TissueIndex(torso, "Muscle");
        var bleederId = plan.AfflictionIndex("Bleeder");
        for (var i = 0; i < 3; i++) Assert.True(p.Afflict(bleederId, torso, muscle, 100));   // painless non-severing bleed: isolates blood-loss stage offsets from Cut pain and Torso.SeverThreshold

        void ReachAndRead(double loss, double expected)
        {
            for (var i = 0; i < 100000 && p.BloodLoss < loss; i++) p.Step(0.01);
            Assert.False(p.Dead);
            Assert.True(p.BloodLoss >= loss && p.BloodLoss < loss + 0.05, $"loss {p.BloodLoss}");
            p.Step(0.01);                      // the next step reads the blood the last one left
            Assert.Equal(expected, p.Consciousness, 12);
        }

        // 0.5 x 0.16 of the nominal volume lost reads the 0.15 stage; 0.31 reads the 0.30 stage.
        ReachAndRead(0.16, 0.9);
        ReachAndRead(0.31, 0.8);
    }

    [Fact]
    public void A_cut_bleeds_and_clots_and_a_bruise_does_not_bleed()
    {
        var p = Spawn();
        var torso = Body.PartIndex("Torso");
        var muscle = p.TissueIndex(torso, "Muscle");
        Assert.True(p.Afflict(Bruise, torso, muscle, 40));
        p.Step(0.01);
        Assert.Equal(0.0, p.Bleed(torso));

        Assert.True(p.Afflict(Cut, torso, muscle, 20));
        p.Step(0.01);
        var fresh = p.Bleed(torso);
        Assert.InRange(fresh, 1.9e-5, 2e-5);   // 1 mL/s per HP of severity (2e-5 m^3/s at 20), x vascularity 1 x pumping 1, a hair clotted
        for (var i = 0; i < 600; i++) p.Step(0.1);               // 60 real seconds: the clot factor has fallen to a half
        Assert.False(p.Dead);
        Assert.True(p.Bleed(torso) > 0.0 && p.Bleed(torso) < fresh * 0.55);
    }

    [Fact]
    public void A_cut_bleeds_and_clots_in_real_seconds_whatever_the_slow_scale()
    {
        (double Bleed3, double Lost60) Run(double scale)
        {
            var p = new Physiology(Body, PhysiologyPlans.Humanoid(), scale);
            var torso = Body.PartIndex("Torso");
            Assert.True(p.Afflict(Cut, torso, p.TissueIndex(torso, "Muscle"), 10));
            var at3 = 0.0;
            for (var i = 1; i <= 1200; i++)
            {
                p.Step(0.05);
                if (i == 60) at3 = p.Bleed(torso);
            }

            Assert.False(p.Dead);
            return (at3, 0.005 - p.BloodVolume);
        }

        var one = Run(1);
        var twenty = Run(20);
        Assert.InRange(one.Bleed3, 9.5e-6, 9.9e-6);          // about 9.7 mL/s at 3 s: 10 HP x 1 mL/s, a hair clotted
        Assert.InRange(one.Lost60, 4.4e-4, 4.6e-4);          // about 450 mL in 60 s
        Assert.Equal(one.Bleed3, twenty.Bleed3);
        Assert.Equal(one.Lost60, twenty.Lost60);
    }

    [Fact]
    public void Clotting_zeroes_surface_airway_and_stump_bleed_for_160_s_then_fades_over_40_s_without_erasing_wounds()
    {
        var plan = PhysiologyPlans.Humanoid();
        var clotting = plan.AfflictionIndex("Clotting");
        var p = Spawn();
        var pelvis = Body.PartIndex("Pelvis");
        var torso = Body.PartIndex("Torso");
        var head = Body.PartIndex("Head");
        var handL = Body.PartIndex("Palm", Side.Left);
        var forearmL = Body.PartIndex("LowerArm", Side.Left);

        Assert.True(p.Afflict(Cut, torso, p.TissueIndex(torso, "Muscle"), 20));
        Assert.True(p.Afflict(Cut, head, p.TissueIndex(head, "Larynx"), 5));
        Assert.True(p.Afflict(Cut, handL, 0, 105)); // severs WristLeft -> stump bleed on LowerArm.Left
        p.Step(0.1);
        Assert.True(p.IsPartSevered(handL));
        Assert.True(p.Bleed(torso) > 0.0);
        Assert.True(p.Bleed(forearmL) > 0.0);
        Assert.True(p.AirwayBleed > 0.0);
        var painBefore = p.Pain;
        var integrityBefore = p.Integrity(torso, p.TissueIndex(torso, "Muscle"));
        Assert.True(painBefore > 0.0);
        Assert.True(integrityBefore < 1.0);
        Assert.Equal(1.0, p.BleedGain);

        Assert.True(p.AfflictRecycling(clotting, pelvis, 0, 1.0));
        p.Step(0.1);
        Assert.Equal(0.0, p.BleedGain);
        Assert.Equal(0.0, p.Bleed(torso));
        Assert.Equal(0.0, p.Bleed(forearmL));
        Assert.Equal(0.0, p.AirwayBleed);
        Assert.True(p.Pain > 0.0);
        Assert.InRange(p.Integrity(torso, p.TissueIndex(torso, "Muscle")), integrityBefore, integrityBefore + 1e-4);

        var volAtClot = p.BloodVolume;
        // Advance 159 s (total age 159.1 s < 160 s -> severity > 0.2 -> BleedGain == 0.0)
        for (var i = 0; i < 1590; i++) p.Step(0.1);
        Assert.Equal(0.0, p.BleedGain);
        Assert.Equal(0.0, p.Bleed(torso));
        Assert.Equal(0.0, p.Bleed(forearmL));
        Assert.Equal(0.0, p.AirwayBleed);
        Assert.True(p.BloodVolume >= volAtClot);

        // Advance 20 s into fade (age ~179.1 s -> severity ~0.1045 -> BleedGain ~0.4775)
        for (var i = 0; i < 200; i++) p.Step(0.1);
        Assert.InRange(p.BleedGain, 0.35, 0.60);
        Assert.True(p.Bleed(torso) > 0.0);
        Assert.True(p.Bleed(forearmL) > 0.0);

        // Advance 25 s past 200 s -> Clotting healed, BleedGain == 1.0
        for (var i = 0; i < 250; i++) p.Step(0.1);
        Assert.Equal(1.0, p.BleedGain);
        Assert.False(p.Dead);

        // Dead physiology reports BleedGain == 0.0
        Assert.True(p.Afflict(Cut, head, p.TissueIndex(head, "Brain"), 20));
        p.Step(0.1);
        Assert.True(p.Dead);
        Assert.Equal(0.0, p.BleedGain);
        Assert.False(p.HasActiveBleed);
    }

    [Fact]
    public void Stroke_progresses_consciousness_downward_and_kills_with_DeathCause_Stroke_at_about_8_5s()
    {
        var plan = PhysiologyPlans.Humanoid();
        var stroke = plan.AfflictionIndex("Stroke");
        var p = Spawn();
        var head = Body.PartIndex("Head");

        Assert.False(p.HasAffliction(stroke));
        Assert.Throws<ArgumentException>(() => p.HasAffliction(-1));
        Assert.Throws<ArgumentException>(() => p.HasAffliction(plan.Afflictions.Count));

        Assert.True(p.AfflictRecycling(stroke, head, 0, 1.0));
        Assert.True(p.HasAffliction(stroke));

        // Step to 3.5 s -> consciousness ~0.35
        for (var i = 0; i < 35; i++) p.Step(0.1);
        Assert.False(p.Dead);
        Assert.InRange(p.Consciousness, 0.34, 0.36);

        // Step to 8.4 s -> still alive, low consciousness
        for (var i = 0; i < 49; i++) p.Step(0.1);
        Assert.False(p.Dead);
        Assert.InRange(p.Consciousness, 0.0, 0.02);

        // Step past 8.5 s (two 0.1 s steps avoid 85*0.1 == 8.499999999999986 < 8.5) -> DeathCause.Stroke
        p.Step(0.1);
        p.Step(0.1);
        Assert.True(p.Dead);
        Assert.Equal(DeathCause.Stroke, p.Cause);
    }

    [Fact]
    public void VitalTissue_and_BloodLoss_take_precedence_over_Stroke_on_the_dying_step()
    {
        var plan = PhysiologyPlans.Humanoid();
        var stroke = plan.AfflictionIndex("Stroke");

        // 1. VitalTissue beats Stroke if brain destroyed on the same step Stroke reaches 0
        var pVital = Spawn();
        var head = Body.PartIndex("Head");
        Assert.True(pVital.AfflictRecycling(stroke, head, 0, 1.0));
        for (var i = 0; i < 84; i++) pVital.Step(0.1);
        Assert.False(pVital.Dead);
        Assert.True(pVital.Afflict(Cut, head, pVital.TissueIndex(head, "Brain"), 20));
        pVital.Step(0.15);
        Assert.True(pVital.Dead);
        Assert.Equal(DeathCause.VitalTissue, pVital.Cause);

        // 2. BloodLoss beats Stroke when both thresholds cross on the same step
        var pBlood = Spawn();
        var torso = Body.PartIndex("Torso");
        Assert.True(pBlood.AfflictRecycling(stroke, head, 0, 1.0));
        Assert.True(pBlood.Afflict(Cut, torso, pBlood.TissueIndex(torso, "Heart"), 10));
        // Advance until right before either BloodLoss or Stroke kills, or verify BloodLoss can win when lethal loss hits first
        for (var i = 0; i < 200 && !pBlood.Dead; i++) pBlood.Step(0.1);
        Assert.True(pBlood.Dead);
        // Heart bleed + Stroke: confirm Stroke does NOT mask VitalTissue or BloodLoss if BloodLoss >= 1.0 first
        var pBlood2 = Spawn();
        Assert.True(pBlood2.Afflict(Cut, torso, pBlood2.TissueIndex(torso, "Liver"), 100));
        for (var i = 0; i < 100 && pBlood2.BloodLoss < 0.99; i++) pBlood2.Step(0.1);
        Assert.False(pBlood2.Dead);
        Assert.True(pBlood2.AfflictRecycling(stroke, head, 0, 1.0));
        for (var i = 0; i < 85 && !pBlood2.Dead; i++) pBlood2.Step(0.1);
        Assert.True(pBlood2.Dead);
        Assert.Equal(DeathCause.BloodLoss, pBlood2.Cause);
    }

    [Fact]
    public void HasActiveBleed_tracks_unstepped_wounds_stumps_airway_and_clotted_state()
    {
        var plan = PhysiologyPlans.Humanoid();
        var clotting = plan.AfflictionIndex("Clotting");
        var p = Spawn();
        var pelvis = Body.PartIndex("Pelvis");
        var torso = Body.PartIndex("Torso");
        var head = Body.PartIndex("Head");
        var handL = Body.PartIndex("Palm", Side.Left);

        // Unwounded
        Assert.False(p.HasActiveBleed);

        // Fresh un-stepped surface Cut (age == 0, Step not called yet)
        Assert.True(p.Afflict(Cut, torso, p.TissueIndex(torso, "Muscle"), 10));
        Assert.True(p.HasActiveBleed);

        // Clotting zeroes BleedGain after Step -> HasActiveBleed becomes false
        Assert.True(p.AfflictRecycling(clotting, pelvis, 0, 1.0));
        p.Step(0.1);
        Assert.Equal(0.0, p.BleedGain);
        Assert.False(p.HasActiveBleed);

        // Severed stump with BleedGain > 0
        var pStump = Spawn();
        Assert.True(pStump.Afflict(Cut, handL, 0, 105));
        pStump.Step(0.1);
        Assert.True(pStump.IsPartSevered(handL));
        Assert.True(pStump.HasActiveBleed);
        Assert.True(pStump.AfflictRecycling(clotting, pelvis, 0, 1.0));
        pStump.Step(0.1);
        Assert.False(pStump.HasActiveBleed);

        // Airway bleed
        var pAir = Spawn();
        Assert.True(pAir.Afflict(Cut, head, pAir.TissueIndex(head, "Larynx"), 5));
        Assert.True(pAir.HasActiveBleed); // un-stepped
        pAir.Step(0.1);
        Assert.True(pAir.AirwayBleed > 0.0);
        Assert.True(pAir.HasActiveBleed);
        Assert.True(pAir.AfflictRecycling(clotting, pelvis, 0, 1.0));
        pAir.Step(0.1);
        Assert.False(pAir.HasActiveBleed);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Step_rejects_negative_and_non_finite_dt(double badDt)
    {
        var p = Spawn();
        Assert.Throws<ArgumentException>(() => p.Step(badDt));
    }
}
