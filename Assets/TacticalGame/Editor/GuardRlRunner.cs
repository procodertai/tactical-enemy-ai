using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TacticalGame.Coordination;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TacticalGame.Editor
{
    // Run only through the Python launcher in a dedicated headless Editor process.
    public static class GuardRlRunner
    {
        const float FrameStep = 1f / 60f;
        const int Protocol = 3;
        const string PlayerAgent = "player", GuardAgent = "guard";
        static TcpClient socket;
        static StreamReader reader;
        static StreamWriter writer;
        static GameSession game;
        static TargetDummy guard;
        static DecisionState[] squadGuardStates;
        static ScriptedMissionRoute route;
        static PlayerCombatTrial combatTrial;
        static DecisionState playerState, guardState;
        static Command nextReset;
        static string map, scenarioMode, episodeScenario;
        static string captureDirectory;
        static RenderTexture captureTarget;
        static Texture2D capturePixels;
        static int captureFrame;
        static int horizon, firstFrame, lastFrame;
        static bool waiting, finished, optionsChanged, previousReloadEnabled;
        static bool joint, trainPlayer, trainGuard, useCombatBot, combatPlayer;
        static EnterPlayModeOptions previousOptions;

        sealed class DecisionState
        {
            public readonly string Agent;
            public readonly TargetDummy SelectedGuard;
            public float[] Observation;
            public float PlayerHealth, GuardHealth, CombatBonus;
            public int Objectives, GuardsDown;

            public DecisionState(string agent, TargetDummy selectedGuard = null)
            {
                Agent = agent;
                SelectedGuard = selectedGuard;
                PlayerHealth = game.player.health.Current;
                if (selectedGuard != null) GuardHealth = selectedGuard.health.Current;
                Objectives = game.Completed;
                GuardsDown = game.TargetsDown;
            }
        }

        [Serializable]
        sealed class Command
        {
            public string command = "";
            public int action = int.MinValue, seed = -1, guard = -1;
            public bool ruleBasedPlayer, utilityGuard, squadPpo;
        }

        [Serializable]
        sealed class Message
        {
            public int protocol = Protocol;
            public string kind, agent, outcome, guard, scenario;
            public string[] ppoGuards;
            public int mask, frames, objectives, guardsDown, shotsFired, returnFireOpportunities, returnFireResponses, returnFireHits;
            public float[] observation;
            public float reward, playerReward, guardReward, playerHealth, guardHealth, returnFireBonus;
        }

        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use the headless RL launcher.");
            try
            {
                map = Arg("-guardRlMap");
                if (map != "Substation" && map != "RailDepot") throw new ArgumentException("Unknown mission " + map);
                string agent = Arg("-guardRlAgent");
                joint = agent == "joint";
                trainPlayer = joint || agent == PlayerAgent;
                trainGuard = joint || agent == GuardAgent;
                if (!trainPlayer && !trainGuard) throw new ArgumentException("Unknown training agent " + agent);
                useCombatBot = trainPlayer || Arg("-guardRlOpponent") == "bot";
                combatPlayer = trainPlayer && Arg("-guardRlPlayerStyle") == "combat";
                scenarioMode = Arg("-guardRlScenario");
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "-guardRlCapture") >= 0)
                {
                    captureDirectory = Arg("-guardRlCapture");
                    Directory.CreateDirectory(captureDirectory);
                }
                horizon = int.Parse(Arg("-guardRlSeconds"));
                if (horizon < 1 || horizon > 360) throw new ArgumentOutOfRangeException(nameof(horizon));
                socket = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, ReceiveTimeout = 120000, SendTimeout = 120000 };
                socket.Connect(IPAddress.Loopback, int.Parse(Arg("-guardRlPort")));
                var stream = socket.GetStream();
                reader = new StreamReader(stream, Encoding.UTF8);
                writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                Send(new Message { kind = "hello" });
                ReadReset();
                if (finished) return;

                EditorSceneManager.OpenScene("Assets/TacticalGame/Scenes/" + map + ".unity");
                previousReloadEnabled = EditorSettings.enterPlayModeOptionsEnabled;
                previousOptions = EditorSettings.enterPlayModeOptions;
                optionsChanged = true;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                Application.runInBackground = true;
                EditorApplication.update += Tick;
                EditorApplication.isPlaying = true;
            }
            catch (Exception error) { Exit(error); }
        }

        static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            int position = Array.IndexOf(args, name);
            if (position < 0 || position + 1 == args.Length) throw new ArgumentException("Missing " + name);
            return args[position + 1];
        }

        static void Tick()
        {
            try
            {
                if (!EditorApplication.isPlaying || Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                if (waiting)
                {
                    var active = GameSession.Instance;
                    if (active != null && active != game && active.State == RoundState.Briefing &&
                        active.squadCoordinator != null && active.squadCoordinator.MemberCount == active.targets.Length)
                        BeginEpisode(active);
                    return;
                }
                if (captureTarget != null && (Time.frameCount - firstFrame) % 4 == 0)
                    CaptureFrame();
                if (game.State == RoundState.Won) EndEpisode("Extracted");
                else if (game.State == RoundState.Lost) EndEpisode(game.Remaining <= 0f ? "MissionTimeout" : "PlayerDefeated");
                else if (game.State != RoundState.Playing) throw new InvalidOperationException("The training mission stopped playing.");
                else if (Time.frameCount - firstFrame >= horizon * 60) EndEpisode("Horizon");
                else if (route != null && !route.Walk()) EndEpisode("RouteBlocked");
            }
            catch (Exception error) { Exit(error); }
        }

        static void BeginEpisode(GameSession active)
        {
            game = active;
            combatTrial = null;
            if (!game.useUtilitySquad || game.player.health.invulnerable || game.targets.Length == 0)
                throw new InvalidOperationException("The training scene must use the normal squad and vulnerable player.");
            Time.captureDeltaTime = FrameStep;
            Time.fixedDeltaTime = FrameStep;
            Time.maximumDeltaTime = FrameStep;
            Application.targetFrameRate = -1;
            UnityEngine.Random.InitState(nextReset.seed);
            game.SetAiMode(GuardAiMode.Squad);
            episodeScenario = useCombatBot && !trainPlayer && nextReset.seed % 4 == 0 ? "hunt" : "standard";
            if (trainPlayer && (scenarioMode == "pressure" || (scenarioMode == "mixed" && nextReset.seed % 2 == 0)))
                episodeScenario = PlayerCombatTrial.ContestObjective(game, nextReset.seed);
            if (useCombatBot)
            {
                var random = new System.Random(nextReset.seed);
                var skill = BotProfiles.PickSkill(random);
                var goal = episodeScenario == "hunt" ? BotGoal.Hunt : BotGoal.Objective;
                var bot = game.player.gameObject.AddComponent<PlayerBot>();
                bot.Configure(BotProfiles.Sample(skill, random), goal, nextReset.seed);
                if (trainPlayer && !nextReset.ruleBasedPlayer)
                {
                    bot.TrainingPolicy = SelectPlayer;
                    bot.CommitTrainingEngagement = combatPlayer;
                    combatTrial = new PlayerCombatTrial(game, bot);
                }
            }
            else
            {
                game.player.enabled = false;
                route = new ScriptedMissionRoute(game, (nextReset.seed & 1) != 0);
            }

            guard = null;
            guardState = null;
            squadGuardStates = null;
            if (nextReset.squadPpo)
            {
                if (!joint || nextReset.utilityGuard || game.targets.Length != 3)
                    throw new InvalidOperationException("Squad PPO evaluation requires three guards in joint mode.");
                squadGuardStates = new DecisionState[game.targets.Length];
                for (int i = 0; i < squadGuardStates.Length; i++)
                    squadGuardStates[i] = CreateGuardState(game.targets[i], true);
            }
            else if (trainGuard)
            {
                guard = game.targets[nextReset.guard % game.targets.Length];
                guardState = CreateGuardState(guard, !nextReset.utilityGuard);
            }
            playerState = trainPlayer ? new DecisionState(PlayerAgent) : null;
            firstFrame = Time.frameCount;
            waiting = false;
            game.Begin();
            if (captureDirectory != null)
            {
                captureTarget = new RenderTexture(960, 540, 24);
                capturePixels = new Texture2D(960, 540, TextureFormat.RGB24, false);
                captureFrame = 0;
                File.WriteAllText(Path.Combine(captureDirectory, "markers.csv"), "frame,role,label,x,y,alive\n");
                game.GodViewCamera.aspect = (float)captureTarget.width / captureTarget.height;
                game.ToggleGodView();
            }
        }

        static DecisionState CreateGuardState(TargetDummy member, bool attachPpo)
        {
            var controller = member.GetComponent<UtilityEnemyController>();
            if (controller == null || !controller.enabled) throw new InvalidOperationException("Missing Utility controller.");
            var state = new DecisionState(GuardAgent, member);
            if (attachPpo)
                controller.TrainingPolicy = (input, mask, age, shared) => Select(state, input, mask, age, shared);
            return state;
        }

        static void CaptureFrame()
        {
            Camera camera = game.GodViewCamera;
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;
            try
            {
                camera.targetTexture = captureTarget;
                camera.Render();
                RenderTexture.active = captureTarget;
                capturePixels.ReadPixels(new Rect(0, 0, 960, 540), 0, 0, false);
                File.WriteAllBytes(Path.Combine(captureDirectory, $"frame-{captureFrame:D05}.jpg"),
                    capturePixels.EncodeToJPG(88));
                var markers = new StringBuilder();
                AppendMarker(markers, camera, "player", "Player", game.player.transform.position,
                    game.player.health.IsAlive);
                foreach (var member in game.targets)
                {
                    bool learned = nextReset.squadPpo || (!nextReset.utilityGuard && member == guard);
                    AppendMarker(markers, camera, learned ? "ppo" : "utility",
                        (learned ? "PPO " : "Guard ") + member.EnemyId, member.Position, member.IsAlive);
                }
                foreach (var terminal in game.objectives)
                    AppendMarker(markers, camera, "objective", terminal.letter + (terminal.Completed ? " online" : ""),
                        terminal.transform.position, true);
                AppendMarker(markers, camera, "objective", "Exit", game.exitGate.transform.position, true);
                File.AppendAllText(Path.Combine(captureDirectory, "markers.csv"), markers.ToString());
                captureFrame++;
            }
            finally
            {
                RenderTexture.active = previousActive;
                camera.targetTexture = previousTarget;
            }
        }

        static void AppendMarker(StringBuilder sink, Camera camera, string role, string label,
            Vector3 position, bool alive)
        {
            Vector3 point = camera.WorldToViewportPoint(position + Vector3.up * .8f);
            float x = point.x * captureTarget.width;
            float y = (1f - point.y) * captureTarget.height;
            sink.AppendLine(FormattableString.Invariant($"{captureFrame},{role},{label},{x:F1},{y:F1},{(alive ? 1 : 0)}"));
        }

        static EnemyAction? Select(DecisionState state, UtilityInputs input, int mask, float age, bool shared)
        {
            if (waiting || finished) return null;
            int action = Exchange(state, Observe(input, mask, age, shared), mask, 8);
            return action < 0 ? (EnemyAction?)null : (EnemyAction)action;
        }

        static BotIntent? SelectPlayer(BotSenses x)
        {
            if (waiting || finished) return null;
            int mask = 1 << (int)BotIntent.Advance;
            if (x.SeesGuard && x.Ammo > 0 && !x.IsReloading) mask |= 1 << (int)BotIntent.Engage;
            if (x.IsReloading || (x.Ammo < x.Magazine && x.Reserve > 0)) mask |= 1 << (int)BotIntent.Reload;
            if (x.CoverAvailable) mask |= 1 << (int)BotIntent.TakeCover;
            if (x.HasMemory) mask |= 1 << (int)BotIntent.Search;
            if (x.EngagementCommitted) mask = 1 << (int)BotIntent.Engage;
            float[] observation = {
                Mathf.Clamp01(x.Health01), Mathf.Clamp01(x.Ammo / (float)Mathf.Max(1, x.Magazine)),
                Mathf.Clamp01(x.Reserve / (5f * Mathf.Max(1, x.Magazine))), Flag(x.SeesGuard),
                Flag(x.HasMemory), Flag(x.IsReloading), Flag(x.CoverAvailable), Flag(x.InCover), Flag(x.UnderFire),
                x.HasMemory ? Mathf.Clamp01(x.MemoryAge / 10f) : 1f,
                game.Completed / (float)Mathf.Max(1, game.objectives.Length),
                Mathf.Clamp01(game.Remaining / game.roundSeconds), 0f, 0f, 0f, 0f, 0f
            };
            for (int i = 0; i < 5; i++) observation[12 + i] = Flag((mask & (1 << i)) != 0);
            int action = Exchange(playerState, observation, mask, 5);
            return action < 0 ? (BotIntent?)null : (BotIntent)action;
        }

        static string GuardId => guard != null ? guard.EnemyId : "";

        static string ActingGuardId(DecisionState state) =>
            state.SelectedGuard != null ? state.SelectedGuard.EnemyId : GuardId;

        static int Exchange(DecisionState state, float[] observation, int mask, int actionCount)
        {
            try
            {
                bool reset = state.Observation == null;
                state.Observation = observation;
                var message = reset
                    ? new Message { kind = "reset", agent = state.Agent, observation = observation, mask = mask, guard = ActingGuardId(state) }
                    : Transition(state, mask, "");
                if (joint) message.kind = "decision";
                Send(message);
                var command = Read();
                if (command.command == "close") { Exit(null); return -1; }
                if (command.command != "step") throw new InvalidDataException("Expected step.");
                if (command.action == -1) return -1;
                if ((uint)command.action >= (uint)actionCount || (mask & (1 << command.action)) == 0)
                    throw new InvalidDataException("Invalid action " + command.action + " for mask " + mask);
                return command.action;
            }
            catch (Exception error) { Exit(error); return -1; }
        }

        static float Flag(bool value) => value ? 1f : 0f;

        static float[] Observe(UtilityInputs x, int mask, float age, bool shared)
        {
            var features = new float[28]
            {
                Mathf.Clamp01(x.HealthFraction), Mathf.Clamp01(x.Ammo / (float)Mathf.Max(1, x.Capacity)),
                Mathf.Clamp01(x.Reserve / (3f * Mathf.Max(1, x.Capacity))), Flag(x.Visible), Flag(x.ShotBlocked),
                x.Visible || x.HasKnownTarget ? Mathf.Clamp01(x.Distance / Mathf.Max(1f, x.Range * 2f)) : 1f,
                Flag(x.HasKnownTarget), Flag(shared), Mathf.Clamp01(age / 20f), Flag(x.CanMove),
                Flag(x.AtTacticalPosition), Flag(x.CoverReady), Flag(x.FlankReady), Flag(x.RetreatReady),
                Flag(x.SupportReady), Flag(x.SettlingAfterDefense),
                Flag(x.Role == SquadRole.Unassigned), Flag(x.Role == SquadRole.Attacker),
                Flag(x.Role == SquadRole.Flanker), Flag(x.Role == SquadRole.Support),
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f
            };
            for (int action = 0; action < 8; action++) features[20 + action] = Flag((mask & (1 << action)) != 0);
            return features;
        }

        static Message Transition(DecisionState state, int mask, string outcome)
        {
            bool player = state.Agent == PlayerAgent;
            float hp = game.player.health.Current, guardHp = GuardHealth(state.SelectedGuard);
            int objectives = game.Completed;
            int guardsDown = game.TargetsDown;
            float playerLoss = (state.PlayerHealth - hp) / game.player.health.maximum;
            int objectiveGain = objectives - state.Objectives;
            float reward;
            if (player)
            {
                reward = -.75f * playerLoss + .35f * objectiveGain + .1f * (guardsDown - state.GuardsDown) - .002f;
                if (combatPlayer && combatTrial != null) reward += combatTrial.Bonus - state.CombatBonus;
                state.CombatBonus = combatTrial?.Bonus ?? 0f;
                if (outcome == "Extracted") reward += 1f;
                else if (outcome == "PlayerDefeated") reward -= 1f;
            }
            else
            {
                reward = playerLoss - .5f * (state.GuardHealth - guardHp) / state.SelectedGuard.health.maximum - .1f * objectiveGain;
                if (outcome == "PlayerDefeated") reward += 1f;
                else if (outcome == "Extracted") reward -= 1f;
            }
            state.PlayerHealth = hp;
            state.GuardHealth = guardHp;
            state.Objectives = objectives;
            state.GuardsDown = guardsDown;
            return new Message
            {
                kind = "step", agent = state.Agent, observation = state.Observation, mask = mask, outcome = outcome, reward = reward, scenario = episodeScenario,
                frames = Time.frameCount - firstFrame, guard = ActingGuardId(state), playerHealth = hp,
                guardHealth = guardHp, objectives = objectives, guardsDown = guardsDown, shotsFired = game.ShotsFired,
                returnFireOpportunities = combatTrial?.Opportunities ?? 0, returnFireResponses = combatTrial?.Responses ?? 0,
                returnFireHits = combatTrial?.Hits ?? 0, returnFireBonus = combatPlayer ? combatTrial?.Bonus ?? 0f : 0f
            };
        }

        static float GuardHealth(TargetDummy selectedGuard)
        {
            if (selectedGuard != null) return selectedGuard.health.Current;
            float sum = 0f;
            foreach (var member in game.targets) sum += member.health.Current;
            return sum / game.targets.Length;
        }

        static void EndEpisode(string outcome)
        {
            if ((trainPlayer && !nextReset.ruleBasedPlayer && playerState.Observation == null) ||
                (guardState != null && !nextReset.utilityGuard && guardState.Observation == null))
                throw new InvalidOperationException("Episode ended before every participating policy made a decision.");
            if (joint)
            {
                var player = Transition(playerState, 0, outcome);
                var result = guardState != null ? Transition(guardState, 0, outcome) : player;
                result.kind = "episode_end";
                result.ppoGuards = squadGuardStates != null
                    ? Array.ConvertAll(squadGuardStates, state => state.SelectedGuard.EnemyId)
                    : nextReset.utilityGuard ? Array.Empty<string>() : new[] { GuardId };
                result.agent = null;
                result.observation = null;
                result.playerReward = player.reward;
                result.guardReward = guardState != null ? result.reward : 0f;
                Send(result);
            }
            else Send(Transition(playerState ?? guardState, 0, outcome));
            ReadReset();
            if (!finished) game.LoadMission(map);
        }

        static void ReadReset()
        {
            nextReset = Read();
            if (nextReset.command == "close") { Exit(null); return; }
            if (nextReset.command != "reset" || nextReset.seed < 0 || nextReset.guard < 0)
                throw new InvalidDataException("Expected a reset with a nonnegative seed and guard index.");
            waiting = true;
        }

        static void Send(Message message) => writer.WriteLine(JsonUtility.ToJson(message));

        static Command Read()
        {
            string line = reader.ReadLine();
            if (line == null) throw new EndOfStreamException("Python trainer disconnected.");
            return JsonUtility.FromJson<Command>(line);
        }

        static void Exit(Exception error)
        {
            if (finished) return;
            finished = true;
            EditorApplication.update -= Tick;
            socket?.Close();
            if (captureTarget != null) captureTarget.Release();
            if (optionsChanged)
            {
                EditorSettings.enterPlayModeOptionsEnabled = previousReloadEnabled;
                EditorSettings.enterPlayModeOptions = previousOptions;
            }
            if (error != null) Debug.LogException(error);
            EditorApplication.delayCall += () => EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
