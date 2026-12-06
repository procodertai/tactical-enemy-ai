using System.Diagnostics;
using TacticalGame.Coordination;
using UnityEngine;

namespace TacticalGame
{
    [RequireComponent(typeof(EnemyWeapon), typeof(TargetDummy))]
    public sealed partial class UtilityEnemyController : MonoBehaviour
    {
        public EnemyObservationProvider observations;
        PathMover tacticalNavigation;
        [Min(.01f)] public float decisionInterval = .2f;
        [Min(0)] public float minimumHold = .5f, switchMargin = .05f;
        public bool showOverlay = true;
        public EnemyAction CurrentAction { get; private set; }
        public bool HasDecision => initialized;
        public SightingReport? TeammateSighting { get; private set; }
        public string SharedSightingSource => TeammateSighting?.ReporterId;
        public string LastSwitch { get; private set; } = "Waiting for mission";
        public ActionScore[] Scores { get; private set; }
        public int DecisionCount { get; private set; }
        public int PpoDecisionCount { get; private set; }
        public double TotalDecisionMilliseconds => decisionTicks * (1000.0 / Stopwatch.Frequency);
        long decisionTicks;
        EnemyWeapon weapon;
        TargetDummy target;
        TacticalMovement movement;
        UtilityInputs inputs;
        const float TeammateMemorySeconds = 20f;
        SightingReport? rememberedTeammateSighting;
        float decisionLeft, held;
        bool initialized;
        bool showGodViewScores;
        GuardPpoPolicy.Workspace ppoWorkspace;
#if UNITY_EDITOR
        // The headless Python experiment can override guard decisions independently of the playable mode.
        public System.Func<UtilityInputs, int, float, bool, EnemyAction?> TrainingPolicy { get; set; }
#endif

        void Awake()
        {
            weapon = GetComponent<EnemyWeapon>(); target = GetComponent<TargetDummy>();
            // Safety for manually attached controllers as well as the authored demo.
            var baseline = GetComponent<BasicGuard>();
            if (baseline != null) baseline.enabled = false;
        }

        public void SetNavigation(PathMover navigation)
        {
            if (tacticalNavigation == navigation) return;
            movement?.Stop();
            tacticalNavigation = navigation;
            movement = navigation != null ? new TacticalMovement(GetComponent<TargetDummy>(), navigation) : null;
        }

        void Update()
        {
            if (demoNavigation != null) { UpdateDemo(); return; }
            var game = GameSession.Instance;
            if (Input.GetKeyDown(KeyCode.F2) && (tacticalNavigation == null || target.EnemyId == "01"))
            {
                if (game != null && game.GodView) showGodViewScores = !showGodViewScores;
                else showOverlay = !showOverlay;
            }
            useGUILayout = game != null && game.GodView ? showGodViewScores : showOverlay;
            string previousSource = SharedSightingSource;
            TeammateSighting = null;
            if (game == null || game.State != RoundState.Playing || !target.IsAlive)
            {
                if (game == null || game.State != RoundState.Paused || !target.IsAlive) movement?.Stop();
                weapon.HideEffects();
                return;
            }
            if (observations == null) { movement?.Stop(); weapon.StopAiming(); LastSwitch = "Missing observation provider"; return; }
            float dt = Time.deltaTime;
            weapon.Tick(dt);
            var observation = observations.Observe(weapon.range);
            var squad = target.SquadCoordinator;
            bool chaseOnly = game.useUtilitySquad && game.AiMode == GuardAiMode.ChaseOnly;
            var knowledge = ResolveKnowledge(observation, chaseOnly ? null : squad);
            movement?.RefreshClaim();
            held += dt; decisionLeft -= dt;
            inputs = new UtilityInputs { HealthFraction = target.health.Current / target.health.maximum,
                Ammo = weapon.Ammo, Capacity = weapon.magazineSize, Reserve = weapon.Reserve,
                Visible = observation.Visible, Distance = observation.Distance, Range = weapon.range,
                ShotBlocked = observation.Visible && observation.Distance <= weapon.range && !weapon.HasClearShot(observation.AimPoint),
                CanMove = movement != null, HasKnownTarget = knowledge.HasValue,
                AtTacticalPosition = movement != null && movement.AtMarker,
                CoverReady = movement != null && movement.CanSelect(EnemyAction.TakeCover),
                FlankReady = movement != null && movement.CanSelect(EnemyAction.Flank),
                RetreatReady = movement != null && movement.CanSelect(EnemyAction.FallBack),
                SupportReady = movement != null && movement.CanSelect(EnemyAction.Support),
                SettlingAfterDefense = movement != null && movement.SettlingAfterDefense,
                Role = squad != null ? squad.GetRole(target.EnemyId) : SquadRole.Unassigned };
            // Availability changes bypass the normal decision interval and commitment.
            bool invalid = (CurrentAction == EnemyAction.Fire && !UtilityScorer.CanFire(inputs)) ||
                (movement != null && !movement.CanSelect(CurrentAction));
            bool respondToSighting = SharedSightingSource != null && SharedSightingSource != previousSource;
            if (!weapon.IsReloading && (decisionLeft <= 0f || invalid || !initialized || respondToSighting))
            {
                long started = Stopwatch.GetTimestamp();
                Scores = chaseOnly ? null : UtilityScorer.Evaluate(inputs);
                var next = chaseOnly ? UtilityScorer.SelectChaseOnly(inputs)
                    : UtilityScorer.Select(Scores, CurrentAction, initialized && !(respondToSighting && CurrentAction == EnemyAction.Hold),
                        held, minimumHold, switchMargin);
                var ppo = game.PpoPolicy;
                bool usePolicy = ppo != null;
#if UNITY_EDITOR
                usePolicy |= TrainingPolicy != null;
#endif
                bool usedRuntimePpo = false;
                if (!chaseOnly && usePolicy)
                {
                    bool committed = initialized && held < minimumHold && !(respondToSighting && CurrentAction == EnemyAction.Hold);
                    int legal = PolicyActionMask(next, committed);
                    var policyInputs = inputs;
                    // A hidden target's position comes only from perception memory or a squad report.
                    if (!inputs.Visible && knowledge.HasValue)
                        policyInputs.Distance = Vector3.Distance(transform.position, knowledge.Value.ObservedPosition);
                    float age = knowledge.HasValue ? Mathf.Max(0f, Time.time - knowledge.Value.ObservedAt) : 0f;
                    EnemyAction? chosen;
#if UNITY_EDITOR
                    if (TrainingPolicy != null)
                        chosen = TrainingPolicy(policyInputs, legal, age, TeammateSighting.HasValue);
                    else
#endif
                    {
                        if (ppoWorkspace == null) ppoWorkspace = new GuardPpoPolicy.Workspace();
                        chosen = ppo.Select(policyInputs, legal, age, TeammateSighting.HasValue, ppoWorkspace);
                        usedRuntimePpo = chosen.HasValue;
                        if (usedRuntimePpo) PpoDecisionCount++;
                    }
                    if (chosen.HasValue && (uint)chosen.Value < GuardPpoPolicy.ActionCount &&
                        (legal & (1 << (int)chosen.Value)) != 0)
                        next = chosen.Value;
                }
                decisionTicks += Stopwatch.GetTimestamp() - started;
                DecisionCount++;
                if (!initialized || next != CurrentAction)
                {
                    LastSwitch = (initialized ? CurrentAction.ToString() : "Start") + " → " + next;
                    if (usedRuntimePpo) LastSwitch += " (PPO)";
                    else if (Scores != null)
                        foreach (var score in Scores) if (score.Action == next) LastSwitch += ": " + score.Reason;
                    CurrentAction = next; held = 0f; initialized = true;
                }
                decisionLeft = decisionInterval;
            }
            movement?.Step(CurrentAction, knowledge, !chaseOnly, TeammateSighting.HasValue);
            if (weapon.IsReloading) return;
            if (CurrentAction == EnemyAction.Reload) { weapon.TryReload(); return; }
            if (CurrentAction == EnemyAction.Fire)
            {
                Face(observation.AimPoint, dt);
                weapon.TryFire(observation.AimPoint, dt);
                return;
            }
            weapon.StopAiming();
            if (movement != null && !tacticalNavigation.IsMoving && knowledge.HasValue && CurrentAction != EnemyAction.FallBack)
                Face(knowledge.Value.ObservedPosition, dt);
        }

        int PolicyActionMask(EnemyAction utility, bool committed)
        {
            int available = 0;
            foreach (var score in Scores)
            {
                if (!score.Available) continue;
                if (score.Priority == ActionPriority.Rule) return 1 << (int)utility;
                if (score.Priority == ActionPriority.Scored) available |= 1 << (int)score.Action;
            }
            int current = 1 << (int)CurrentAction;
            if (committed && (available & current) != 0) return current;
            return available != 0 ? available : 1 << (int)EnemyAction.Hold;
        }

        SightingReport? ResolveKnowledge(EnemyObservation observation, SquadCoordinator squad)
        {
            var local = observation.KnownTarget;
            if (squad == null || !squad.CoordinationEnabled)
            {
                rememberedTeammateSighting = null;
                return local;
            }

            bool hasLiveSighting = squad.TryGetSharedSighting(out var shared);
            if (hasLiveSighting)
                rememberedTeammateSighting = shared.Report.ReporterId == target.EnemyId ? (SightingReport?)null : shared.Report;
            if (rememberedTeammateSighting.HasValue)
            {
                var remembered = rememberedTeammateSighting.Value;
                if (Time.time - remembered.ObservedAt > TeammateMemorySeconds ||
                    (local.HasValue && observation.KnownTargetFromVision && local.Value.ObservedAt >= remembered.ObservedAt))
                    rememberedTeammateSighting = null;
            }
            if (observation.Visible) return local;

            var received = rememberedTeammateSighting;
            // A guard can still use its own fresh broadcast if it has lost its local observation.
            if (hasLiveSighting && shared.Report.ReporterId == target.EnemyId) received = shared.Report;
            if (!received.HasValue) return local;
            bool fromTeammate = received.Value.ReporterId != target.EnemyId;
            if (local.HasValue && (observation.KnownTargetFromVision || !fromTeammate) &&
                local.Value.ObservedAt >= received.Value.ObservedAt) return local;
            if (fromTeammate) TeammateSighting = received;
            return received;
        }

        void Face(Vector3 point, float deltaTime)
        {
            Vector3 facing = point - transform.position;
            facing.y = 0f;
            if (facing.sqrMagnitude > .01f)
                target.body.rotation = Quaternion.Slerp(target.body.rotation, Quaternion.LookRotation(facing), deltaTime * 6f);
        }

        void OnDisable()
        {
            TeammateSighting = rememberedTeammateSighting = null;
            movement?.Stop();
            demoNavigation?.Stop();
            if (weapon != null) { weapon.StopAiming(); weapon.HideEffects(); }
        }

        void OnGUI()
        {
            if (demoNavigation != null) return;
            var game = GameSession.Instance;
            if (weapon == null || !(game != null && game.GodView ? showGodViewScores : showOverlay)) return;
            GUILayout.BeginArea(new Rect(Screen.width - 470, 130, 450, 330), GUI.skin.box); // right side: HUD and squad panel use the left
            bool chaseOnly = game != null && game.AiMode == GuardAiMode.ChaseOnly;
            GUILayout.Label((chaseOnly ? "CHASE ONLY" : "UTILITY AI") + " — Guard " + target.targetId + " [F2]");
            var perception = (observations as PerceptionObservation)?.Perception;
            GUILayout.Label(perception != null ? $"Perception (R4): {perception.State}{(perception.CanSeeTarget ? ", sees player" : "")}" : "Perception: not connected");
            GUILayout.Label($"Health {inputs.HealthFraction:P0} | Ammo {weapon.Ammo}/{weapon.magazineSize} + {weapon.Reserve}");
            GUILayout.Label($"Visible {inputs.Visible} | Distance {inputs.Distance:F1}m | Range {weapon.range:F1}m");
            string role = GuardPerception.DebugView ? inputs.Role + " / " : "";
            GUILayout.Label(role + CurrentAction + (weapon.IsReloading ? " (finishing reload)" : ""));
            if (SharedSightingSource != null) GUILayout.Label("Using Guard " + SharedSightingSource + "'s shared sighting");
            if (tacticalNavigation != null && tacticalNavigation.TryGetRouteGoal(out var destination))
                GUILayout.Label("Moving to " + destination.ToString("F1"));
            if (!weapon.Active) GUILayout.Label("Combat suspended or enemy defeated");
            if (Scores != null) foreach (var score in Scores)
                GUILayout.Label($"{score.Action}: {(score.Available ? score.Score?.ToString("F2") ?? score.Priority.ToString() : "unavailable")} — {score.Reason}");
            GUILayout.Label("Last change: " + LastSwitch);
            GUILayout.EndArea();
        }
    }
}
