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
        const int Protocol = 2;
        static TcpClient socket;
        static StreamReader reader;
        static StreamWriter writer;
        static GameSession game;
        static TargetDummy guard;
        static ScriptedMissionRoute route;
        static Command nextReset;
        static string map;
        static int horizon, firstFrame, lastFrame, lastObjectives, lastGuardsDown;
        static float lastPlayerHealth, lastGuardHealth;
        static float[] lastObservation;
        static bool waiting, finished, optionsChanged, previousReloadEnabled;
        static bool trainPlayer, useCombatBot;
        static EnterPlayModeOptions previousOptions;

        [Serializable]
        sealed class Command
        {
            public string command = "";
            public int action = int.MinValue, seed = -1, guard = -1;
        }

        [Serializable]
        sealed class Message
        {
            public int protocol = Protocol;
            public string kind, outcome, guard;
            public int mask, frames, objectives, guardsDown, shotsFired;
            public float[] observation;
            public float reward, playerHealth, guardHealth;
        }

        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use the headless RL launcher.");
            try
            {
                map = Arg("-guardRlMap");
                if (map != "Substation" && map != "RailDepot") throw new ArgumentException("Unknown mission " + map);
                trainPlayer = Arg("-guardRlAgent") == "player";
                useCombatBot = trainPlayer || Arg("-guardRlOpponent") == "bot";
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
            if (!game.useUtilitySquad || game.player.health.invulnerable || game.targets.Length == 0)
                throw new InvalidOperationException("The training scene must use the normal squad and vulnerable player.");
            Time.captureDeltaTime = FrameStep;
            Time.fixedDeltaTime = FrameStep;
            Time.maximumDeltaTime = FrameStep;
            Application.targetFrameRate = -1;
            UnityEngine.Random.InitState(nextReset.seed);
            game.SetAiMode(GuardAiMode.Squad);
            if (useCombatBot)
            {
                var random = new System.Random(nextReset.seed);
                var skill = BotProfiles.PickSkill(random);
                var goal = !trainPlayer && nextReset.seed % 4 == 0 ? BotGoal.Hunt : BotGoal.Objective;
                var bot = game.player.gameObject.AddComponent<PlayerBot>();
                bot.Configure(BotProfiles.Sample(skill, random), goal, nextReset.seed);
                if (trainPlayer) bot.TrainingPolicy = SelectPlayer;
            }
            else
            {
                game.player.enabled = false;
                route = new ScriptedMissionRoute(game, (nextReset.seed & 1) != 0);
            }

            if (!trainPlayer)
            {
                guard = game.targets[nextReset.guard % game.targets.Length];
                var controller = guard.GetComponent<UtilityEnemyController>();
                if (controller == null || !controller.enabled) throw new InvalidOperationException("Missing Utility controller.");
                controller.TrainingPolicy = Select;
            }
            lastPlayerHealth = game.player.health.Current;
            lastGuardHealth = GuardHealth();
            lastObjectives = game.Completed;
            lastGuardsDown = game.TargetsDown;
            lastObservation = null;
            firstFrame = Time.frameCount;
            waiting = false;
            game.Begin();
        }

        static EnemyAction? Select(UtilityInputs input, int mask, float age, bool shared)
        {
            if (waiting || finished) return null;
            int action = Exchange(Observe(input, mask, age, shared), mask, 8);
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
            float[] observation = {
                Mathf.Clamp01(x.Health01), Mathf.Clamp01(x.Ammo / (float)Mathf.Max(1, x.Magazine)),
                Mathf.Clamp01(x.Reserve / (5f * Mathf.Max(1, x.Magazine))), Flag(x.SeesGuard),
                Flag(x.HasMemory), Flag(x.IsReloading), Flag(x.CoverAvailable), Flag(x.InCover), Flag(x.UnderFire),
                x.HasMemory ? Mathf.Clamp01(x.MemoryAge / 10f) : 1f,
                game.Completed / (float)Mathf.Max(1, game.objectives.Length),
                Mathf.Clamp01(game.Remaining / game.roundSeconds), 0f, 0f, 0f, 0f, 0f
            };
            for (int i = 0; i < 5; i++) observation[12 + i] = Flag((mask & (1 << i)) != 0);
            int action = Exchange(observation, mask, 5);
            return action < 0 ? (BotIntent?)null : (BotIntent)action;
        }

        static string GuardId => guard != null ? guard.EnemyId : "";

        static int Exchange(float[] observation, int mask, int actionCount)
        {
            try
            {
                bool reset = lastObservation == null;
                lastObservation = observation;
                Send(reset ? new Message { kind = "reset", observation = observation, mask = mask, guard = GuardId }
                    : Transition(mask, ""));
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

        static Message Transition(int mask, string outcome)
        {
            float hp = game.player.health.Current, guardHp = GuardHealth();
            int objectives = game.Completed;
            int guardsDown = game.TargetsDown;
            float playerLoss = (lastPlayerHealth - hp) / game.player.health.maximum;
            int objectiveGain = objectives - lastObjectives;
            float reward;
            if (trainPlayer)
            {
                reward = -.75f * playerLoss + .35f * objectiveGain + .1f * (guardsDown - lastGuardsDown) - .002f;
                if (outcome == "Extracted") reward += 1f;
                else if (outcome == "PlayerDefeated") reward -= 1f;
            }
            else
            {
                reward = playerLoss - .5f * (lastGuardHealth - guardHp) / guard.health.maximum - .1f * objectiveGain;
                if (outcome == "PlayerDefeated") reward += 1f;
                else if (outcome == "Extracted") reward -= 1f;
            }
            lastPlayerHealth = hp;
            lastGuardHealth = guardHp;
            lastObjectives = objectives;
            lastGuardsDown = guardsDown;
            return new Message
            {
                kind = "step", observation = lastObservation, mask = mask, outcome = outcome, reward = reward,
                frames = Time.frameCount - firstFrame, guard = GuardId, playerHealth = hp,
                guardHealth = guardHp, objectives = objectives, guardsDown = guardsDown, shotsFired = game.ShotsFired
            };
        }

        static float GuardHealth()
        {
            if (guard != null) return guard.health.Current;
            float sum = 0f;
            foreach (var member in game.targets) sum += member.health.Current;
            return sum / game.targets.Length;
        }

        static void EndEpisode(string outcome)
        {
            if (lastObservation == null) throw new InvalidOperationException("Episode ended without any decisions.");
            Send(Transition(0, outcome));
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
