using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MSCLoader;
using UnityEngine;

internal sealed class FirstRace
{
    private const int CashStake = 1000;
    private const int CashPayout = 2000;
    private const int SatsumaPayout = 10000;
    private const string PhaseSaveKey = "FirstRacePhase";
    private const string WagerSaveKey = "FirstRaceWager";
    private const string CashStageSaveKey = "CashStageCleared";
    private const string GameSaveFile = "defaultES2File.txt";
    private const string KeySaveTag = GameSaveFile + "?tag=KeySatsuma";
    private const float InteractionRange = 4f;
    private const float OfferRangeAtTeimo = 44f;
    private const float MaxInteractionSpeed = 3f;
    private const float RevRange = 10f;
    private const float MaxStartSpeed = 2f;
    private const float StartLineTolerance = 2.5f;
    private const float DriverSeatRange = 5f;
    private const float StartingRpm = 3000f;
    private const float RevDuration = 0.25f;
    private const int TeimoReferenceWaypoint = 6;
    private const int TeimoStopWaypoint = 33;
    private const int VillageDepartureWaypointCount = 22;
    private const float ParkingDeceleration = 7f;
    private const float StoppedSpeed = 0.6f;
    private const float LeaveDelay = 10f;
    private const int TownDepartureWaypointCount = 14;
    private const float MaxRoadJoinOffset = 9f;
    private const int HighwayCheckpointWaypoint = 331;
    private const int LastJunctionBoostWaypoint = 80;
    private const float JunctionPowerMultiplier = 1.15f;
    private const float JunctionBoostSeconds = 8f;

    private enum Phase
    {
        Available = 0,
        Wagered = 1,
        Racing = 2,
        FormerReturning = 3,
        PayoutReady = 4,
        PlayerWon = 5,
        ResumeWager = 7
    }

    private enum Wager { Cash, SatsumaKey }

    private readonly Mod mod;
    private readonly Rigidbody car;
    private readonly Transform player;
    private readonly FsmBool playerInCar;
    private readonly FsmString currentVehicle;
    private readonly FsmFloat wallet;
    private readonly FsmInt satsumaKey;
    private readonly PlayMakerFSM navigation;
    private readonly PlayMakerFSM throttle;
    private readonly SetGameObject villageRoute;
    private readonly SetIntValue villageEnd;
    private readonly SetGameObject highwayRoute;
    private readonly SetIntValue highwayEnd;
    private readonly FsmInt waypointStart;
    private readonly Vector3[] outboundWaypoints;
    private readonly Vector3[] villageDepartureWaypoints;
    private readonly Vector3 teimoPosition;
    private readonly RaceGate halfway;
    private readonly RaceGate finish;
    private readonly RaceGate teimoStop;
    private readonly FsmFloat brakeTarget;
    private readonly RaceReturn raceReturn;
    private readonly Transform driverHead;
    private readonly FsmString interactionLabel;
    private readonly FsmBool usePrompt;
    private readonly Drivetrain janiEngine;
    private readonly Transform junction;
    private readonly FloatCompare junctionExit;
    private readonly CollisionDetectionMode drivingCollisionMode;
    private RaceProgress playerProgress;
    private RaceProgress janiProgress;
    private Drivetrain entrant;
    private bool janiParkedAtTeimo;
    private bool janiFinished;
    private bool approachingStop;
    private bool brakingToPark;
    private float previousBrakeTarget;
    private float leaveAt;
    private bool heldForRace;
    private Phase phase;
    private Wager wager;
    private bool cashStageCleared;
    private int departureWaypoint;
    private Drivetrain vehicleEngine;
    private string vehicleIdentity;
    private float nextEngineSearch;
    private float revTime;
    private bool enteredJunction;
    private bool usedJunctionBoost;
    private float unboostedPower;
    private float boostUntil;
    private string ownedPrompt;

    private FirstRace(Mod mod, Rigidbody car, Transform player, FsmBool playerInCar, FsmString currentVehicle, FsmFloat wallet, FsmInt satsumaKey,
        PlayMakerFSM navigation, PlayMakerFSM throttle, SetGameObject villageRoute, SetIntValue villageEnd,
        SetGameObject highwayRoute, SetIntValue highwayEnd, FsmInt waypointStart, RaceReturn raceReturn,
        FsmString interactionLabel, FsmBool usePrompt, Vector3[] outboundWaypoints,
        Vector3[] villageDepartureWaypoints, FsmFloat brakeTarget, int returnWaypointIndex)
    {
        this.mod = mod;
        this.car = car;
        this.player = player;
        this.playerInCar = playerInCar;
        this.currentVehicle = currentVehicle;
        this.wallet = wallet;
        this.satsumaKey = satsumaKey;
        this.navigation = navigation;
        this.throttle = throttle;
        this.villageRoute = villageRoute;
        this.villageEnd = villageEnd;
        this.highwayRoute = highwayRoute;
        this.highwayEnd = highwayEnd;
        this.waypointStart = waypointStart;
        this.raceReturn = raceReturn;
        this.interactionLabel = interactionLabel;
        this.usePrompt = usePrompt;
        this.outboundWaypoints = outboundWaypoints;
        this.villageDepartureWaypoints = villageDepartureWaypoints;
        this.brakeTarget = brakeTarget;
        Transform driverAnimations = car.transform.Find("Driver/Animations");
        PlayMakerFSM driver = driverAnimations == null ? null : FindFsm(driverAnimations.gameObject, "Logic");
        FsmGameObject head = driver == null ? null : driver.FsmVariables.FindFsmGameObject("Head");
        driverHead = head == null || head.Value == null ? null : head.Value.transform;
        Transform highway = highwayRoute.gameObject.Value.transform;
        Transform village = villageRoute.gameObject.Value.transform;
        teimoPosition = Waypoint(village, TeimoReferenceWaypoint).position;
        halfway = MakeGate(highway, HighwayCheckpointWaypoint, 16f);
        finish = MakeGate(village, returnWaypointIndex, 12f);
        // Village 33 runs past the stock Trackfield 290 stop, approaching from the highway.
        teimoStop = MakeGate(village, TeimoStopWaypoint, 0f);
        drivingCollisionMode = car.collisionDetectionMode;
        janiEngine = car.GetComponent<Drivetrain>();
        PlayMakerFSM brakes = FindFsm(navigation.gameObject, "Brakezones");
        if (brakes != null)
        {
            FsmGameObject marker = brakes.FsmVariables.FindFsmGameObject("Brakezone4");
            junction = marker == null || marker.Value == null ? null : marker.Value.transform;
            FsmState brakeState = brakes.Fsm.GetState("Brake 1");
            if (brakeState != null)
            {
                junctionExit = Array.Find(brakeState.Actions, action =>
                {
                    FloatCompare check = action as FloatCompare;
                    return check != null && check.float2 != null && check.greaterThan != null && check.greaterThan.Name == "FINISHED";
                }) as FloatCompare;
            }
        }
        if (janiEngine == null || junction == null || junctionExit == null)
            ModConsole.Error("[JaniRace] Could not bind the Ricochet's junction exit boost.");
        else
            ModConsole.Print("[JaniRace] Junction power boost is armed outside the " + junctionExit.float2.Value + " m braking zone.");
    }

    internal static FirstRace TryCreate(Mod mod, Rigidbody car, Transform navigationObject, int returnWaypointIndex)
    {
        FsmVariables globals = FsmVariables.GlobalVariables;
        FsmGameObject savePlayer = globals.FindFsmGameObject("SavePlayer");
        GameObject player = savePlayer == null ? null : savePlayer.Value;
        if (player == null)
            player = GameObject.Find("PLAYER");

        PlayMakerFSM crouch = player == null ? null : FindFsm(player, "Crouch");
        FsmBool playerInCar = crouch == null ? null : crouch.FsmVariables.FindFsmBool("PlayerInCar");
        if (playerInCar == null)
            playerInCar = globals.FindFsmBool("PlayerInCar");

        FsmFloat wallet = globals.FindFsmFloat("PlayerMoney");
        FsmString interactionLabel = globals.FindFsmString("GUIinteraction");
        FsmBool usePrompt = globals.FindFsmBool("GUIuse");
        PlayMakerFSM navigation = navigationObject == null ? null : FindFsm(navigationObject.gameObject, "Navigation");
        PlayMakerFSM throttle = FindFsm(car.gameObject, "Throttle");
        FsmFloat brakeTarget = throttle == null ? null : throttle.FsmVariables.FindFsmFloat("TargetSpeed");
        if (player == null || playerInCar == null || wallet == null || navigation == null || throttle == null ||
            brakeTarget == null || interactionLabel == null || usePrompt == null)
        {
            ModConsole.Error("[JaniRace] Could not bind the player, native interaction HUD, wallet, or race controls.");
            return null;
        }

        FsmState villageState = navigation.Fsm.GetState("VILLAGE");
        FsmState highwayState = navigation.Fsm.GetState("ROAD RACE");
        RaceReturn raceReturn = RaceReturn.Bind(navigation, returnWaypointIndex);
        if (villageState == null || highwayState == null || raceReturn == null ||
            navigation.Fsm.GetState("Add waypoint") == null || navigation.Fsm.GetState("Add waypoint 2") == null)
        {
            ModConsole.Error("[JaniRace] Could not find the highway and village route states.");
            return null;
        }

        SetGameObject villageRoute = Array.Find(villageState.Actions, action => action is SetGameObject) as SetGameObject;
        SetIntValue villageEnd = Array.Find(villageState.Actions, action => action is SetIntValue) as SetIntValue;
        SetGameObject highwayRoute = Array.Find(highwayState.Actions, action => action is SetGameObject) as SetGameObject;
        SetIntValue highwayEnd = Array.Find(highwayState.Actions, action => action is SetIntValue) as SetIntValue;
        FsmInt waypointStart = navigation.FsmVariables.FindFsmInt("WaypointStart");
        if (villageRoute == null || villageRoute.gameObject.Value == null || villageEnd == null ||
            highwayRoute == null || highwayRoute.gameObject.Value == null || highwayEnd == null || waypointStart == null)
        {
            ModConsole.Error("[JaniRace] Could not resolve the highway and village waypoint lists.");
            return null;
        }

        Transform highway = highwayRoute.gameObject.Value.transform;
        Transform village = villageRoute.gameObject.Value.transform;
        Vector3[] outboundWaypoints = ReadWaypoints(highway, 0, TownDepartureWaypointCount);
        Vector3[] villageDeparture = ReadWaypoints(village, TeimoStopWaypoint - 2, VillageDepartureWaypointCount);
        if (outboundWaypoints == null || villageDeparture == null || !HasWaypoints(highway,
                HighwayCheckpointWaypoint - 1, HighwayCheckpointWaypoint, HighwayCheckpointWaypoint + 1) ||
            !HasWaypoints(village, TeimoReferenceWaypoint,
                returnWaypointIndex - 1, returnWaypointIndex, returnWaypointIndex + 1))
        {
            ModConsole.Error("[JaniRace] Could not find the start, halfway checkpoint, or finish markers.");
            return null;
        }

        var race = new FirstRace(mod, car, player.transform, playerInCar, globals.FindFsmString("PlayerCurrentVehicle"),
            wallet, globals.FindFsmInt("PlayerKeySatsuma"), navigation, throttle, villageRoute, villageEnd, highwayRoute,
            highwayEnd, waypointStart, raceReturn, interactionLabel, usePrompt, outboundWaypoints,
            villageDeparture, brakeTarget, returnWaypointIndex);
        race.Load();
        return race;
    }

    private static PlayMakerFSM FindFsm(GameObject owner, string name)
    {
        return Array.Find(owner.GetComponents<PlayMakerFSM>(), candidate => candidate.FsmName == name);
    }

    private static Transform Waypoint(Transform route, int index)
    {
        return route.Find(index.ToString());
    }

    private static bool HasWaypoints(Transform route, params int[] indices)
    {
        return Array.TrueForAll(indices, index => Waypoint(route, index) != null);
    }

    private static Vector3[] ReadWaypoints(Transform route, int start, int count)
    {
        var waypoints = new Vector3[count];
        for (int i = 0; i < waypoints.Length; i++)
        {
            Transform point = Waypoint(route, start + i);
            if (point == null)
                return null;

            waypoints[i] = point.position;
            waypoints[i].y = 0f;
        }
        return waypoints;
    }

    private static RaceGate MakeGate(Transform route, int index, float halfWidth)
    {
        return new RaceGate(Waypoint(route, index).position,
            Waypoint(route, index + 1).position - Waypoint(route, index - 1).position, halfWidth);
    }

    private void Load()
    {
        cashStageCleared = SaveLoad.ReadValue<bool>(mod, CashStageSaveKey);
        wager = SaveLoad.ReadValue<int>(mod, WagerSaveKey) == (int)Wager.SatsumaKey ? Wager.SatsumaKey : Wager.Cash;
        Phase saved = (Phase)SaveLoad.ReadValue<int>(mod, PhaseSaveKey);
        switch (saved)
        {
            case Phase.Wagered:
            case Phase.Racing:
            case Phase.FormerReturning:
            case Phase.ResumeWager:
                if (wager == Wager.Cash || HasSatsumaKey)
                    phase = Phase.ResumeWager;
                break;
            case Phase.PayoutReady:
            case Phase.PlayerWon:
                phase = Phase.PayoutReady;
                break;
        }

        ModConsole.Print("[JaniRace] Stock spawn and roaming route are active. Race phase is " + phase +
            ". Cash stage cleared " + cashStageCleared + ".");
    }

    internal void Save()
    {
        SaveLoad.WriteValue(mod, CashStageSaveKey, cashStageCleared);
        SaveLoad.WriteValue(mod, WagerSaveKey, (int)wager);
        SaveLoad.WriteValue(mod, PhaseSaveKey, (int)phase);
    }

    internal void Update()
    {
        if (car == null || player == null || Time.timeScale <= 0f)
        {
            SetPrompt(null);
            return;
        }
        if (!car.gameObject.activeInHierarchy)
        {
            SetPrompt(null);
            SuspendRace();
            return;
        }

        if (approachingStop)
            UpdateFinishApproach();

        switch (phase)
        {
            case Phase.Available:
            case Phase.ResumeWager:
            case Phase.PayoutReady:
                UpdateInteraction();
                break;
            case Phase.Wagered:
                CheckRev((player.position - car.position).sqrMagnitude);
                break;
            case Phase.Racing:
            case Phase.PlayerWon:
                TrackRace();
                break;
        }
    }

    private void UpdateInteraction()
    {
        if (phase == Phase.Available && janiParkedAtTeimo && Time.time >= leaveAt)
            LeaveTeimo();

        if (approachingStop || playerInCar.Value || car.velocity.sqrMagnitude > MaxInteractionSpeed * MaxInteractionSpeed ||
            (car.position - teimoPosition).sqrMagnitude > OfferRangeAtTeimo * OfferRangeAtTeimo || !LookingAtJani())
        {
            SetPrompt(null);
            return;
        }

        bool canChooseSatsuma = phase == Phase.Available && cashStageCleared && HasSatsumaKey;
        string label = phase == Phase.PayoutReady ? "COLLECT " + PayoutAmount + " MK FROM JANI" :
            phase == Phase.ResumeWager ? "RESUME RACE WITH JANI" :
            canChooseSatsuma ? "BET 1000 MK (LEFT) / SATSUMA KEY (RIGHT)" : "BET 1000 MK WITH JANI";
        SetPrompt(label);
        bool leftClick = Input.GetMouseButtonDown(0);
        bool satsumaClick = !leftClick && canChooseSatsuma && Input.GetMouseButtonDown(1);
        if (!leftClick && !satsumaClick)
            return;

        SetPrompt(null);
        if (phase == Phase.PayoutReady)
        {
            wallet.Value += PayoutAmount;
            phase = Phase.Available;
            leaveAt = Time.time + LeaveDelay;
            if (wager == Wager.SatsumaKey)
                Log("Collected 10,000 mk from Jani.");
            else
            {
                bool unlockedNow = !cashStageCleared;
                cashStageCleared = true;
                Log(unlockedNow ? "Collected 2,000 mk. You can now wager your Satsuma key with Jani." :
                    "Collected 2,000 mk from Jani.");
            }
        }
        else
        {
            PlaceBet(phase == Phase.ResumeWager ? wager : satsumaClick ? Wager.SatsumaKey : Wager.Cash);
        }
    }

    private bool LookingAtJani()
    {
        Camera camera = Camera.main;
        if (camera == null)
            return false;

        Ray aim = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        if (driverHead == null)
        {
            Transform hit = NearestSolidHit(aim, InteractionRange);
            return hit != null && hit.IsChildOf(car.transform);
        }

        Vector3 headOffset = driverHead.position - aim.origin;
        float distance = Vector3.Dot(headOffset, aim.direction);
        if (distance <= 0f || distance > InteractionRange || (headOffset - aim.direction * distance).sqrMagnitude > 0.64f)
            return false;

        Transform blocker = NearestSolidHit(aim, distance);
        return blocker == null || blocker.IsChildOf(car.transform);
    }

    private static Transform NearestSolidHit(Ray aim, float distance)
    {
        Transform nearest = null;
        foreach (RaycastHit hit in Physics.RaycastAll(aim, distance, Physics.DefaultRaycastLayers))
        {
            if (hit.collider.isTrigger || hit.distance >= distance)
                continue;

            nearest = hit.transform;
            distance = hit.distance;
        }
        return nearest;
    }

    private void SetPrompt(string label)
    {
        if (label != null)
        {
            usePrompt.Value = true;
            interactionLabel.Value = label;
        }
        else if (ownedPrompt != null && interactionLabel.Value == ownedPrompt)
        {
            interactionLabel.Value = string.Empty;
            usePrompt.Value = false;
        }
        ownedPrompt = label;
    }

    private bool HasSatsumaKey { get { return satsumaKey != null && satsumaKey.Value > 0; } }
    private int PayoutAmount { get { return wager == Wager.SatsumaKey ? SatsumaPayout : CashPayout; } }
    private string PayoutText { get { return wager == Wager.SatsumaKey ? "10,000 mk" : "2,000 mk"; } }

    private void PlaceBet(Wager selectedWager)
    {
        if (selectedWager == Wager.SatsumaKey && !HasSatsumaKey)
        {
            phase = Phase.Available;
            Log("You need the Satsuma key to make that wager.");
            return;
        }
        if (phase == Phase.Available && selectedWager == Wager.Cash && wallet.Value < CashStake)
        {
            Log("You need 1,000 mk to bet with Jani.");
            return;
        }

        departureWaypoint = FindForwardWaypoint(outboundWaypoints);
        if (departureWaypoint < 0)
        {
            Log("Wait for Jani to stop facing the highway.");
            return;
        }

        if (phase == Phase.Available && selectedWager == Wager.Cash)
            wallet.Value -= CashStake;

        wager = selectedWager;
        HoldInPlace();
        phase = Phase.Wagered;
        Log((wager == Wager.SatsumaKey ? "Satsuma key wagered. " : "Bet placed. ") +
            "Stop within 10 m of Jani and rev to 3,000 RPM.");
    }

    private int FindForwardWaypoint(Vector3[] waypoints)
    {
        Vector3 position = car.position;
        position.y = 0f;
        Vector3 forward = car.rotation * Vector3.forward;
        forward.y = 0f;
        forward = forward.normalized;

        // Join an outbound road segment only if its next point is in front of the stopped car.
        float closest = MaxRoadJoinOffset * MaxRoadJoinOffset;
        int waypoint = -1;
        for (int next = 1; next < waypoints.Length; next++)
        {
            Vector3 segment = waypoints[next] - waypoints[next - 1];
            Vector3 toTarget = waypoints[next] - position;
            if (Vector3.Dot(forward, segment.normalized) <= 0.25f || Vector3.Dot(forward, toTarget) <= 1f)
                continue;

            Vector3 fromSegmentStart = position - waypoints[next - 1];
            float fraction = Mathf.Clamp01(Vector3.Dot(fromSegmentStart, segment) / segment.sqrMagnitude);
            float lateralOffset = (fromSegmentStart - segment * fraction).sqrMagnitude;
            if (lateralOffset < closest)
            {
                waypoint = next;
                closest = lateralOffset;
            }
        }
        return waypoint;
    }

    private void SuspendRace()
    {
        if (phase == Phase.Wagered || phase == Phase.Racing)
            phase = Phase.ResumeWager;
        else if (phase == Phase.PlayerWon)
            phase = Phase.PayoutReady;

        raceReturn.SetEnabled(false);
        RestoreJunctionPower();
        RestoreBrakeTarget();
        if (heldForRace)
        {
            ReleaseParking();
            navigation.enabled = true;
        }
        janiParkedAtTeimo = false;
        approachingStop = false;
        revTime = 0f;
    }

    private void CheckRev(float distance)
    {
        if (wager == Wager.SatsumaKey && !HasSatsumaKey)
        {
            ReleaseParking();
            throttle.SendEvent("ACCELERATE");
            navigation.enabled = true;
            phase = Phase.Available;
            Log("The Satsuma key is required to start this race.");
            return;
        }

        Drivetrain engine = playerInCar.Value && distance <= RevRange * RevRange
            ? FindPlayerEngine() : null;
        if (engine == null || engine.gameObject == car.gameObject || engine.rpm < StartingRpm || !AtStart(engine))
        {
            revTime = 0f;
            return;
        }

        revTime += Time.deltaTime;
        if (revTime >= RevDuration)
            StartLap(engine);
    }

    private bool AtStart(Drivetrain engine)
    {
        Vector3 offset = engine.transform.position - car.position;
        if (offset.sqrMagnitude > RevRange * RevRange ||
            Vector3.Dot(offset, car.rotation * Vector3.forward) > StartLineTolerance)
            return false;

        Rigidbody body = engine.GetComponentInParent<Rigidbody>();
        return body == null || body.velocity.sqrMagnitude <= MaxStartSpeed * MaxStartSpeed;
    }

    private Drivetrain FindPlayerEngine()
    {
        Drivetrain seatedEngine = player.GetComponentInParent<Drivetrain>();
        if (seatedEngine != null)
            return seatedEngine;

        // The C4 follows its seat without parenting PLAYER and sets PlayerCurrentVehicle to "C4".
        string identity = currentVehicle == null ? null : currentVehicle.Value;
        if (string.IsNullOrEmpty(identity))
            return null;

        if (vehicleIdentity != identity)
        {
            vehicleIdentity = identity;
            vehicleEngine = null;
            nextEngineSearch = 0f;
        }

        if (vehicleEngine != null && vehicleEngine.isActiveAndEnabled &&
            (vehicleEngine.transform.position - player.position).sqrMagnitude <= DriverSeatRange * DriverSeatRange)
            return vehicleEngine;
        if (Time.time < nextEngineSearch)
            return null;

        nextEngineSearch = Time.time + 0.25f;
        vehicleEngine = null;
        float closestDistance = DriverSeatRange * DriverSeatRange;
        foreach (Drivetrain candidate in UnityEngine.Object.FindObjectsOfType<Drivetrain>())
        {
            if (!candidate.isActiveAndEnabled || candidate.gameObject == car.gameObject ||
                candidate.gameObject.name.IndexOf(identity, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            float distance = (candidate.transform.position - player.position).sqrMagnitude;
            if (distance < closestDistance)
            {
                closestDistance = distance;
                vehicleEngine = candidate;
            }
        }
        return vehicleEngine;
    }

    private void StartLap(Drivetrain engine)
    {
        revTime = 0f;
        phase = Phase.Racing;
        entrant = engine;
        playerProgress.Reset(engine.transform.position);
        janiProgress.Reset(car.position);
        janiParkedAtTeimo = false;
        janiFinished = false;
        enteredJunction = false;
        usedJunctionBoost = false;
        raceReturn.SetEnabled(true);
        BeginDriving(highwayRoute, highwayEnd, departureWaypoint, "DriveRoadrace", "Add waypoint 2");
        ModConsole.Print("[JaniRace] Rev trigger accepted from " + engine.gameObject.name +
            ". Jani is pulling away toward highway waypoint " + departureWaypoint + ".");
        Log("Race started. Pass the highway checkpoint, then finish at Teimo's.");
    }

    private void BeginDriving(SetGameObject route, SetIntValue end, int nextWaypoint, string routeFlag, string waypointState)
    {
        navigation.Fsm.RestartOnEnable = true;
        navigation.enabled = false;
        foreach (FsmBool flag in navigation.FsmVariables.BoolVariables)
        {
            if (flag.Name.StartsWith("Drive", StringComparison.Ordinal))
                flag.Value = flag.Name == routeFlag;
        }

        route.variable.Value = route.gameObject.Value;
        end.intVariable.Value = end.intValue.Value;
        waypointStart.Value = nextWaypoint;
        string stockStart = navigation.Fsm.StartState;
        navigation.Fsm.StartState = waypointState;
        ReleaseParking();
        throttle.SendEvent("ACCELERATE");
        navigation.enabled = true;
        navigation.Fsm.StartState = stockStart;
    }

    private void TrackRace()
    {
        UpdateJunctionPower();
        float playerFinish = float.PositiveInfinity;
        if (phase == Phase.Racing && entrant != null && playerInCar.Value && FindPlayerEngine() == entrant)
        {
            bool alreadyQualified = playerProgress.PassedHalfway;
            playerFinish = playerProgress.Advance(entrant.transform.position, halfway, finish);
            if (!alreadyQualified && playerProgress.PassedHalfway)
                Log("Highway checkpoint cleared. Finish at Teimo's.");
            if (!playerProgress.PassedHalfway)
                playerFinish = float.PositiveInfinity;
        }
        else
        {
            playerProgress.BreakSample();
        }

        float janiFinish = janiFinished ? float.PositiveInfinity : janiProgress.Advance(car.position, halfway, finish);
        float qualifiedJaniFinish = janiProgress.PassedHalfway ? janiFinish : float.PositiveInfinity;
        if (phase == Phase.Racing && playerFinish < qualifiedJaniFinish)
        {
            phase = Phase.PlayerWon;
            Log("You won. Collect " + PayoutText + " once Jani parks at Teimo's.");
        }

        if (!float.IsPositiveInfinity(janiFinish))
        {
            janiFinished = true;
            approachingStop = true;
            raceReturn.SetEnabled(false);
            RestoreJunctionPower();
            if (phase == Phase.Racing && janiProgress.PassedHalfway)
            {
                phase = Phase.Available;
                if (wager == Wager.SatsumaKey)
                {
                    RevokeSatsumaKey();
                    Log("Jani won the race and took your Satsuma key.");
                }
                else
                    Log("Jani won the 2,000 mk pot. You lost your 1,000 mk stake.");
            }
        }

        if (phase == Phase.PlayerWon && janiParkedAtTeimo)
        {
            phase = Phase.PayoutReady;
            Log("You won. Click Jani at Teimo's to collect " + PayoutText + ".");
        }
    }

    private void UpdateFinishApproach()
    {
        float speedSquared = car.velocity.sqrMagnitude;
        if (!brakingToPark)
        {
            float brakingDistance = speedSquared / (2f * ParkingDeceleration) + 2f;
            if (teimoStop.DistanceBefore(car.position) > brakingDistance)
                return;

            previousBrakeTarget = brakeTarget.Value;
            brakingToPark = true;
        }

        if (speedSquared > StoppedSpeed * StoppedSpeed)
        {
            brakeTarget.Value = 1f;
            string state = throttle.ActiveStateName;
            if (state != "Brake 2" && state != "State 2" && state != "Stopped")
                throttle.SendEvent("FULLSTOP");
            return;
        }

        HoldInPlace();
        RestoreBrakeTarget();
        approachingStop = false;
        janiParkedAtTeimo = true;
        leaveAt = Time.time + LeaveDelay;
        ModConsole.Print("[JaniRace] Jani stopped at Teimo's after driving past the finish.");
    }

    private void RestoreBrakeTarget()
    {
        if (!brakingToPark)
            return;

        brakeTarget.Value = previousBrakeTarget;
        brakingToPark = false;
    }

    private void LeaveTeimo()
    {
        janiParkedAtTeimo = false;
        int next = FindForwardWaypoint(villageDepartureWaypoints);
        if (next >= 0)
        {
            BeginDriving(villageRoute, villageEnd, TeimoStopWaypoint - 2 + next, "DriveVillage", "Add waypoint");
            return;
        }

        ReleaseParking();
        throttle.SendEvent("ACCELERATE");
        navigation.enabled = true;
    }

    private void RevokeSatsumaKey()
    {
        satsumaKey.Value = 0;
        try
        {
            // A new game has no native save to patch until the player first saves it.
            if (ES2.Exists(GameSaveFile))
                ES2.Save(0, KeySaveTag);
        }
        catch (Exception error)
        {
            ModConsole.Error("[JaniRace] Could not write KeySatsuma immediately. The game's next save can persist the key loss. " + error.Message);
        }
    }

    private void UpdateJunctionPower()
    {
        if (boostUntil > 0f && Time.time >= boostUntil)
            RestoreJunctionPower();
        if (waypointStart.Value > LastJunctionBoostWaypoint)
            usedJunctionBoost = true;
        if (usedJunctionBoost || junction == null || junctionExit == null || janiEngine == null)
            return;

        float radius = junctionExit.float2.Value;
        if ((car.position - junction.position).sqrMagnitude <= radius * radius)
        {
            enteredJunction = true;
            return;
        }
        if (!enteredJunction || janiEngine.throttle < 0.95f || janiEngine.clutch == null)
            return;

        unboostedPower = janiEngine.powerMultiplier;
        janiEngine.powerMultiplier = unboostedPower * JunctionPowerMultiplier;
        janiEngine.CalcClutchTorque();
        usedJunctionBoost = true;
        boostUntil = Time.time + JunctionBoostSeconds;
        ModConsole.Print("[JaniRace] Jani cleared the junction at full throttle. Power boosted by 15% for 8 seconds.");
    }

    private void RestoreJunctionPower()
    {
        if (boostUntil <= 0f || janiEngine == null)
            return;

        boostUntil = 0f;
        janiEngine.powerMultiplier = unboostedPower;
        if (janiEngine.clutch != null)
            janiEngine.CalcClutchTorque();
    }

    private void HoldInPlace()
    {
        RestoreJunctionPower();
        navigation.enabled = false;
        throttle.SendEvent("FULLSTOP");
        car.velocity = Vector3.zero;
        car.angularVelocity = Vector3.zero;
        car.collisionDetectionMode = CollisionDetectionMode.Discrete;
        car.isKinematic = true;
        heldForRace = true;
    }

    private void ReleaseParking()
    {
        if (!heldForRace)
            return;

        heldForRace = false;
        car.isKinematic = false;
        car.collisionDetectionMode = drivingCollisionMode;
    }

    private static void Log(string message)
    {
        ModConsole.Print("[JaniRace] " + message);
    }

    private sealed class RaceReturn
    {
        private readonly FsmTransition next;
        private readonly string stockState;
        private readonly SetIntValue setStart;
        private readonly FsmInt stockStart;
        private readonly FsmInt raceStart;
        private readonly SetBoolValue selectRoute;
        private readonly FsmBool stockRoute;
        private readonly FsmBool villageRoute;
        private bool enabled;

        private RaceReturn(FsmTransition next, SetIntValue setStart, SetBoolValue selectRoute,
            FsmBool villageRoute, int villageWaypoint)
        {
            this.next = next;
            stockState = next.ToState;
            this.setStart = setStart;
            stockStart = setStart.intValue;
            raceStart = new FsmInt { Value = villageWaypoint };
            this.selectRoute = selectRoute;
            stockRoute = selectRoute.boolVariable;
            this.villageRoute = villageRoute;
        }

        internal static RaceReturn Bind(PlayMakerFSM navigation, int villageWaypoint)
        {
            FsmState end = navigation.Fsm.GetState("End 2");
            if (end == null)
                return null;

            FsmTransition next = Array.Find(end.Transitions,
                transition => transition.EventName == "FINISHED" && transition.ToState == "TRACK FIELD 2");
            SetIntValue start = Array.Find(end.Actions, action =>
            {
                SetIntValue write = action as SetIntValue;
                return write != null && write.intVariable != null && write.intVariable.Name == "WaypointStart";
            }) as SetIntValue;
            SetBoolValue select = Array.Find(end.Actions, action =>
            {
                SetBoolValue write = action as SetBoolValue;
                return write != null && write.boolVariable != null && write.boolVariable.Name == "DriveTrackFieldLoop";
            }) as SetBoolValue;
            FsmBool village = navigation.FsmVariables.FindFsmBool("DriveVillage");
            return next == null || start == null || select == null || village == null
                ? null : new RaceReturn(next, start, select, village, villageWaypoint);
        }

        internal void SetEnabled(bool value)
        {
            if (enabled == value)
                return;

            enabled = value;
            next.ToState = value ? "VILLAGE" : stockState;
            setStart.intValue = value ? raceStart : stockStart;
            selectRoute.boolVariable = value ? villageRoute : stockRoute;
        }
    }

    private struct RaceProgress
    {
        internal bool PassedHalfway;
        private Vector3 previous;
        private bool hasSample;

        internal void Reset(Vector3 position)
        {
            PassedHalfway = false;
            previous = position;
            hasSample = true;
        }

        internal void BreakSample()
        {
            hasSample = false;
        }

        internal float Advance(Vector3 position, RaceGate halfway, RaceGate finish)
        {
            float finishTime = float.PositiveInfinity;
            if (hasSample && (position - previous).sqrMagnitude < 10000f)
            {
                if (!PassedHalfway)
                    PassedHalfway = !float.IsPositiveInfinity(halfway.Crossing(previous, position));
                finishTime = finish.Crossing(previous, position);
            }

            previous = position;
            hasSample = true;
            return finishTime;
        }
    }

    private struct RaceGate
    {
        internal readonly Vector3 Position;
        private readonly Vector3 forward;
        private readonly Vector3 sideways;
        private readonly float halfWidth;

        internal RaceGate(Vector3 position, Vector3 direction, float halfWidth)
        {
            Position = position;
            direction.y = 0f;
            forward = direction.normalized;
            sideways = Vector3.Cross(Vector3.up, forward);
            this.halfWidth = halfWidth;
        }

        internal float Crossing(Vector3 from, Vector3 to)
        {
            float before = DistanceBefore(from);
            float after = DistanceBefore(to);
            if (before <= 0f || after > 0f)
                return float.PositiveInfinity;

            float fraction = before / (before - after);
            Vector3 offset = from + (to - from) * fraction - Position;
            if (Mathf.Abs(Vector3.Dot(offset, sideways)) > halfWidth || Mathf.Abs(offset.y) > 6f)
                return float.PositiveInfinity;
            return fraction;
        }

        internal float DistanceBefore(Vector3 position)
        {
            return Vector3.Dot(Position - position, forward);
        }
    }
}
