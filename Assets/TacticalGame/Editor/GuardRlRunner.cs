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
        const int Protocol = 1;
        static TcpClient socket;
        static StreamReader reader;
        static StreamWriter writer;
        static GameSession game;
        static TargetDummy guard;
        static ScriptedMissionRoute route;
        static Command nextReset;
        static string map;
        static int horizon, firstFrame, lastFrame, lastObjectives;
        static float lastPlayerHealth, lastGuardHealth;
        static float[] lastObservation;
        static bool waiting, finished, optionsChanged, previousReloadEnabled;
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
            public int mask, frames, objectives;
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
                else if (!route.Walk()) EndEpisode("RouteBlocked");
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
            game.player.enabled = false;
            route = new ScriptedMissionRoute(game, (nextReset.seed & 1) != 0);
            guard = game.targets[nextReset.guard % game.targets.Length];
            var controller = guard.GetComponent<UtilityEnemyController>();
            if (controller == null || !controller.enabled) throw new InvalidOperationException("Missing Utility controller.");
            controller.TrainingPolicy = Select;
            lastPlayerHealth = game.player.health.Current;
            lastGuardHealth = guard.health.Current;
            lastObjectives = game.Completed;
            lastObservation = null;
            firstFrame = Time.frameCount;
            waiting = false;
            game.Begin();
        }

        static EnemyAction? Select(UtilityInputs input, int mask, float age, bool shared)
        {
            if (waiting || finished) return null;
            try
            {
                if (lastObservation == null)
                {
                    lastObservation = Observe(input, mask, age, shared);
                    Send(new Message { kind = "reset", observation = lastObservation, mask = mask, guard = guard.EnemyId });
                }
                else
                {
                    lastObservation = Observe(input, mask, age, shared);
                    Send(Transition(mask, ""));
                }
                var command = Read();
                if (command.command == "close") { Exit(null); return null; }
                if (command.command != "step") throw new InvalidDataException("Expected step.");
                if (command.action == -1) return null; // Baseline uses the original Utility result.
                if ((uint)command.action >= 8u || (mask & (1 << command.action)) == 0)
                    throw new InvalidDataException("Invalid action " + command.action + " for mask " + mask);
                return (EnemyAction)command.action;
            }
            catch (Exception error) { Exit(error); return null; }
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
            float hp = game.player.health.Current, ownHp = guard.health.Current;
            int objectives = game.Completed;
            float reward = (lastPlayerHealth - hp) / game.player.health.maximum
                - .5f * (lastGuardHealth - ownHp) / guard.health.maximum
                - .1f * (objectives - lastObjectives);
            if (outcome == "PlayerDefeated") reward += 1f;
            else if (outcome == "Extracted") reward -= 1f;
            lastPlayerHealth = hp;
            lastGuardHealth = ownHp;
            lastObjectives = objectives;
            return new Message
            {
                kind = "step", observation = lastObservation, mask = mask, outcome = outcome, reward = reward,
                frames = Time.frameCount - firstFrame, guard = guard.EnemyId, playerHealth = hp,
                guardHealth = ownHp, objectives = objectives
            };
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
