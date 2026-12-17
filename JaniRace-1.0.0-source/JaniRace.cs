using System;
using System.Globalization;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MSCLoader;
using UnityEngine;

public sealed class JaniRace : Mod
{
    private const float AngularDrag = 1.1f;
    private const float SurfaceGripMultiplier = 2f;
    private const float ExtraLargeBrakeZoneRadius = 65f;
    private const float ExtraSmallBrakeZoneRadius = 15f;
    private const int VillageReturnWaypoint = 29;
    private FirstRace race;

    public override string ID { get { return "JaniRace"; } }
    public override string Name { get { return "Jani Race"; } }
    public override string Author { get { return "Tyguy"; } }
    public override string Version { get { return "1.0.0"; } }
    public override string Description { get { return "Race Jani at Teimo's for cash and a chance to wager your Satsuma key."; } }

    public override void ModSetup()
    {
        SetupFunction(Setup.PreLoad, PrepareJani);
        SetupFunction(Setup.PostLoad, TuneJaniChassis);
        SetupFunction(Setup.Update, UpdateRace);
        SetupFunction(Setup.OnSave, SaveRace);
    }

    private void PrepareJani()
    {
        race = null;
        GameObject npcCars = GameObject.Find("/NPC_CARS");
        Transform ricochet = FindRicochet(npcCars);
        if (ricochet == null)
        {
            ModConsole.Error("[JaniRace] Could not find NPC_CARS/Amikset/KYLAJANI.");
            return;
        }

        Transform navigation = ricochet.Find("NavigationAI");
        TuneGrip(ricochet.GetComponent<CarDynamics>());
        TuneBrakeZones(navigation);
        PreventJaniCrashDeath(ricochet.Find("CrashEvent/DeathForce"));
    }

    private static Transform FindRicochet(GameObject npcCars)
    {
        // Transform.Find also reaches the car while its startup FSM has it inactive.
        return npcCars == null ? null : npcCars.transform.Find("Amikset/KYLAJANI");
    }

    private static void TuneGrip(CarDynamics dynamics)
    {
        if (dynamics == null || dynamics.physicMaterials == null)
        {
            ModConsole.Error("[JaniRace] Could not find the Ricochet's surface grip table.");
            return;
        }

        foreach (MyPhysicMaterial surface in dynamics.physicMaterials)
        {
            if (surface == null || surface.physicMaterial == null)
                continue;

            switch (surface.surfaceType)
            {
                case CarDynamics.SurfaceType.track:
                case CarDynamics.SurfaceType.offroad:
                case CarDynamics.SurfaceType.grass:
                    break;
                default: continue;
            }

            float stock = surface.grip;
            surface.grip = stock * SurfaceGripMultiplier;
            ModConsole.Print(string.Format(CultureInfo.InvariantCulture,
                "[JaniRace] {0} grip {1:G} -> {2:G} ({3:G}x).",
                surface.physicMaterial.name, stock, surface.grip, SurfaceGripMultiplier));
        }
    }

    private static void TuneBrakeZones(Transform navigation)
    {
        PlayMakerFSM zones = navigation == null ? null : Array.Find(navigation.GetComponents<PlayMakerFSM>(),
            candidate => candidate.FsmName == "Brakezones");
        FsmState approach = zones == null ? null : zones.Fsm.GetState("State 1");
        if (approach == null)
        {
            ModConsole.Error("[JaniRace] Could not find Jani's Brakezones FSM.");
            return;
        }

        EnlargeBrakeZone(approach, zones.Fsm.GetState("Brake 1"), "ZONE4", ExtraLargeBrakeZoneRadius);
        EnlargeBrakeZone(approach, zones.Fsm.GetState("Brake 2"), "ZONE5", ExtraLargeBrakeZoneRadius);
        EnlargeBrakeZone(approach, zones.Fsm.GetState("Brake 3"), "ZONE6", ExtraSmallBrakeZoneRadius);
    }

    private static void EnlargeBrakeZone(FsmState approach, FsmState braking, string zoneEvent, float extraRadius)
    {
        FloatCompare entry = FindDistanceCheck(approach, compare => HasEvent(compare.lessThan, zoneEvent));
        FloatCompare exit = FindDistanceCheck(braking, compare => HasEvent(compare.greaterThan, "FINISHED"));
        if (entry == null || exit == null)
        {
            ModConsole.Error("[JaniRace] Could not match both distance checks for " + zoneEvent + ".");
            return;
        }

        // Move both boundaries so the FSM can stay in the braking state over the larger zone.
        float stock = entry.float2.Value;
        entry.float2.Value += extraRadius;
        exit.float2.Value += extraRadius;
        ModConsole.Print(string.Format(CultureInfo.InvariantCulture,
            "[JaniRace] {0} braking radius {1:G} -> {2:G} m.", zoneEvent, stock, entry.float2.Value));
    }

    private static FloatCompare FindDistanceCheck(FsmState state, Predicate<FloatCompare> matchesEvent)
    {
        if (state == null)
            return null;

        foreach (FsmStateAction action in state.Actions)
        {
            FloatCompare compare = action as FloatCompare;
            if (compare != null && compare.float2 != null && !compare.float2.UseVariable && matchesEvent(compare))
                return compare;
        }

        return null;
    }

    private static bool HasEvent(FsmEvent candidate, string name)
    {
        return candidate != null && candidate.Name == name;
    }

    private static void PreventJaniCrashDeath(Transform deathTrigger)
    {
        FixedJoint joint = deathTrigger == null ? null : deathTrigger.GetComponent<FixedJoint>();
        PlayMakerFSM thresholds = deathTrigger == null ? null : Array.Find(deathTrigger.GetComponents<PlayMakerFSM>(),
            candidate => candidate.FsmName == "PlayerDistance");
        if (joint == null || thresholds == null)
        {
            ModConsole.Error("[JaniRace] Could not find Jani's crash-death joint and threshold FSM.");
            return;
        }

        // The Crash FSM starts the fatal sequence when this joint disappears.
        // PlayerDistance would otherwise restore finite break limits while Jani drives.
        thresholds.enabled = false;
        joint.breakForce = float.PositiveInfinity;
        joint.breakTorque = float.PositiveInfinity;
        if (float.IsPositiveInfinity(joint.breakForce) && float.IsPositiveInfinity(joint.breakTorque))
            ModConsole.Print("[JaniRace] Jani's crash-death joint is unbreakable.");
        else
            ModConsole.Error("[JaniRace] The engine did not accept unbreakable limits for Jani's crash-death joint.");
    }

    private void TuneJaniChassis()
    {
        Transform ricochet = FindRicochet(GameObject.Find("/NPC_CARS"));
        Rigidbody chassis = ricochet == null ? null : ricochet.GetComponent<Rigidbody>();
        if (chassis == null)
        {
            ModConsole.Error("[JaniRace] Could not find the chassis Rigidbody at NPC_CARS/Amikset/KYLAJANI.");
            return;
        }

        float original = chassis.angularDrag;
        chassis.angularDrag = AngularDrag;
        ModConsole.Print(string.Format(CultureInfo.InvariantCulture,
            "[JaniRace] Ricochet angular drag {0:G} -> {1:G}.", original, chassis.angularDrag));

        race = FirstRace.TryCreate(this, chassis, ricochet.Find("NavigationAI"), VillageReturnWaypoint);
    }

    private void UpdateRace()
    {
        if (race != null)
            race.Update();
    }

    private void SaveRace()
    {
        if (race != null)
            race.Save();
    }

}
