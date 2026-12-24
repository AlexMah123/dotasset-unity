using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // File contract between the wrapper and the open editor, all under <Project>/Library/DotAsset/Queue:
    //   .alive                 heartbeat JSON (Pid, State, versions), rewritten every HeartbeatSeconds
    //   pending/<id>.json      the wrapper writes a task {Id, RunName, Assets[], ExtraArgs, ExpiresUnix, Caller, Refresh}
    //   processing/<id>.json   the editor claims a task by moving it here
    //   done/<id>.json         the editor writes the RunResult here, the wrapper reads and deletes it
    //   quit.<id>.json              the wrapper asks the editor to close {Id, Force, ExpiresUnix}, taken once no task is pending
    //   quit.<id>.result.json       the editor's answer {Quit, Error}, written before it exits
    //   openscene.<id>.json         the wrapper asks the editor to open scenes {Id, Scenes[], Force, ExpiresUnix}
    //   openscene.<id>.result.json  the editor's answer {Opened, Previous[], PreviousActive, Error}
    // Each caller picks its own <id>, so two callers never take each other's answer.
    // Scripts~/dotasset.py holds the same constants. Change both together.
    public static class TaskQueueProtocol
    {
        public const string QueueRelative = "Library/DotAsset/Queue";
        public const string Pending = "pending";
        public const string Processing = "processing";
        public const string Done = "done";
        public const string AliveFile = ".alive";
        public const string QuitRequest = "quit";
        public const string OpenSceneRequest = "openscene";
        public const string RequestSuffix = ".json";
        public const string ResultSuffix = ".result.json";
        public const double HeartbeatSeconds = 2.0;
    }

    [InitializeOnLoad]
    public static class TaskQueue
    {
        static double nextHeartbeat;
        static double nextScan;
        static bool ready;
        static bool startAttempted;
        static bool processing;
        static string lastState;

        static string QueueRoot
        {
            get { return DotAssetPaths.Combine(DotAssetPaths.ProjectRoot, TaskQueueProtocol.QueueRelative); }
        }

        static string PendingDir
        {
            get { return DotAssetPaths.Combine(QueueRoot, TaskQueueProtocol.Pending); }
        }

        static string ProcessingDir
        {
            get { return DotAssetPaths.Combine(QueueRoot, TaskQueueProtocol.Processing); }
        }

        static string DoneDir
        {
            get { return DotAssetPaths.Combine(QueueRoot, TaskQueueProtocol.Done); }
        }

        static string AlivePath
        {
            get { return DotAssetPaths.Combine(QueueRoot, TaskQueueProtocol.AliveFile); }
        }

        // Disabled with the scripting define DOTASSET_NO_QUEUE, or per editor session from the window.
        public static bool Enabled
        {
            get
            {
#if DOTASSET_NO_QUEUE
                return false;
#else
                return !SessionState.GetBool("DotAsset.QueuePaused", false);
#endif
            }
            set
            {
                SessionState.SetBool("DotAsset.QueuePaused", !value);
                WriteHeartbeat();
            }
        }

        static bool hooked;

        static TaskQueue()
        {
            // Headless Unity serves the queue only when started through Serve. The flag survives domain reloads.
            if (Application.isBatchMode && !SessionState.GetBool("DotAsset.Served", false))
            {
                return;
            }
            Hook();
        }

        // Keeps a headless Unity running as a warm host for the queue, until a quit request.
        public static void Serve()
        {
            SessionState.SetBool("DotAsset.Served", true);
            HostSearchIndex.DoNotStart();
            Hook();
            UnityEngine.Debug.Log("[DotAsset] serving the task queue headless, pid " + Process.GetCurrentProcess().Id);
        }

        static void Hook()
        {
            if (hooked)
            {
                return;
            }
            hooked = true;
            EditorApplication.update += Tick;
            EditorApplication.quitting += OnQuitting;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
        }

        static void Start()
        {
            try
            {
                Directory.CreateDirectory(PendingDir);
                Directory.CreateDirectory(ProcessingDir);
                Directory.CreateDirectory(DoneDir);
                // Before the sweep, so a run that died with the last editor or host is finalized before anything edits.
                RunJournal.RecoverInterrupted();
                SweepStaleProcessing();
                DeleteOldDone();
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[DotAsset] task queue could not start: " + e.Message);
                return;
            }
            ready = true;
            WriteHeartbeat();
        }

        static string CurrentState()
        {
            if (!ready)
            {
                return "starting";
            }
            if (!Enabled)
            {
                return "paused";
            }
            if (EditorApplication.isCompiling)
            {
                return "compiling";
            }
            if (EditorApplication.isUpdating)
            {
                return "importing";
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "playmode";
            }
            if (processing || SceneSettle.Busy || RunDispatcher.IsRunning)
            {
                return "busy";
            }
            return "ready";
        }

        static void Tick()
        {
            // Started from the first update after the domain loaded, not from EditorApplication.delayCall: an editor
            // that never gets focus (launched by --launch on a remote machine) was seen never to run its delay calls.
            if (!startAttempted)
            {
                startAttempted = true;
                Start();
            }
            double now = EditorApplication.timeSinceStartup;
            string state = CurrentState();
            if (now >= nextHeartbeat || state != lastState)
            {
                WriteHeartbeat();
                nextHeartbeat = now + TaskQueueProtocol.HeartbeatSeconds;
            }
            if (state != "ready" || now < nextScan)
            {
                return;
            }
            nextScan = now + 0.25;

            string next = NextPending();
            if (next != null)
            {
                // The run, or the refresh before it, blocks this thread, so the heartbeat says busy for as long as it takes.
                processing = true;
                WriteHeartbeat();
                try
                {
                    Take(next, Application.isBatchMode);
                }
                finally
                {
                    processing = false;
                }
                WriteHeartbeat();
                return;
            }
            HandleOpenSceneRequest();
            HandleQuitRequest();
        }

        // dotasset.py --open-scene, for whoever is not at the machine. The first scene replaces what is open, the
        // rest are added. Refused while an open scene has unsaved changes, unless forced. The answer lists what was
        // open before, so the caller can put it back.
        static void HandleOpenSceneRequest()
        {
            foreach (string requestPath in Requests(TaskQueueProtocol.OpenSceneRequest))
            {
                OpenScenes(requestPath);
            }
        }

        // The <kind>.<id>.json requests waiting in the queue folder, oldest first. One that nobody waits for any more is
        // deleted instead.
        internal static List<string> Requests(string kind)
        {
            if (!Directory.Exists(QueueRoot))
            {
                return new List<string>();
            }
            return Directory.GetFiles(QueueRoot, kind + ".*" + TaskQueueProtocol.RequestSuffix)
                .Select(DotAssetPaths.Normalize)
                .Where(f => f.EndsWith(TaskQueueProtocol.RequestSuffix, StringComparison.Ordinal)
                    && !f.EndsWith(TaskQueueProtocol.ResultSuffix, StringComparison.Ordinal))
                .OrderBy(f => File.GetLastWriteTimeUtc(f)).ThenBy(f => f, StringComparer.Ordinal)
                .Where(f => !DropLeftOver(f)).ToList();
        }

        // A wrapper killed while it waited leaves its request behind. One written before this Unity started was meant
        // for an editor that is gone, one past its ExpiresUnix has no caller left. Neither gets an answer.
        static bool DropLeftOver(string requestPath)
        {
            JObject request;
            string unread;
            DateTime started = DateTime.UtcNow.AddSeconds(-EditorApplication.timeSinceStartup);
            string why = File.GetLastWriteTimeUtc(requestPath) < started ? "it was sent before this editor started"
                : Json.TryReadFile(requestPath, out request, out unread) && IsExpired(request, NowUnix()) ? "it expired, its caller had stopped waiting"
                : null;
            if (why == null)
            {
                return false;
            }
            UnityEngine.Debug.Log("[DotAsset] dropped " + Path.GetFileName(requestPath) + ": " + why);
            TryDelete(requestPath);
            return true;
        }

        static string ResultOf(string requestPath)
        {
            return requestPath.Substring(0, requestPath.Length - TaskQueueProtocol.RequestSuffix.Length) + TaskQueueProtocol.ResultSuffix;
        }

        // A scene file another program wrote is unknown to Unity until it is imported.
        static bool IsScene(string path)
        {
            if ((path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal))
                && AssetScan.HasExtension(path, ".unity") && CreateAssetCommand.OnDiskNotImported(path))
            {
                AssetDatabase.ImportAsset(path);
            }
            return AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(SceneAsset);
        }

        internal static void OpenScenes(string requestPath)
        {
            JObject request;
            string refusal;
            bool read = Json.TryReadFile(requestPath, out request, out refusal);
            TryDelete(requestPath);

            var previous = new JArray();
            UnityEngine.SceneManagement.Scene active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (scene.isLoaded && !string.IsNullOrEmpty(scene.path))
                {
                    previous.Add(scene.path);
                }
            }

            var scenes = new List<string>();
            if (read)
            {
                var list = Json.Get(request, "Scenes") as JArray;
                if (list == null || list.Count == 0 || list.Any(s => s.Type != JTokenType.String))
                {
                    refusal = "\"Scenes\" must be a list of scene paths";
                }
                else
                {
                    scenes.AddRange(list.Select(s => DotAssetPaths.Normalize((string)s)));
                    string missing = scenes.FirstOrDefault(s => !IsScene(s));
                    if (missing != null)
                    {
                        refusal = "no scene at " + missing;
                    }
                }
            }
            if (refusal == null && !Json.LooseBool(request, "Force", false))
            {
                refusal = UnsavedWork("open the scene");
            }
            if (refusal == null)
            {
                try
                {
                    if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
                    {
                        UnityEditor.SceneManagement.StageUtility.GoToMainStage();
                    }
                    // Without the import, opening a scene that is open and was changed on disk shows a modal dialog.
                    foreach (string scene in scenes)
                    {
                        AssetDatabase.ImportAsset(scene, ImportAssetOptions.ForceUpdate);
                    }
                    for (int i = 0; i < scenes.Count; i++)
                    {
                        UnityEditor.SceneManagement.EditorSceneManager.OpenScene(scenes[i],
                            i == 0 ? UnityEditor.SceneManagement.OpenSceneMode.Single : UnityEditor.SceneManagement.OpenSceneMode.Additive);
                    }
                }
                catch (Exception e)
                {
                    refusal = "Unity could not open " + string.Join(", ", scenes) + ": " + e.Message;
                }
            }
            try
            {
                Json.WriteFile(ResultOf(requestPath), new JObject
                {
                    ["Opened"] = refusal == null,
                    ["Previous"] = previous,
                    ["PreviousActive"] = string.IsNullOrEmpty(active.path) ? null : active.path,
                    ["Error"] = refusal,
                });
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[DotAsset] could not answer the open scene request: " + e.Message);
            }
            if (refusal != null)
            {
                UnityEngine.Debug.LogWarning("[DotAsset] open scene request refused: " + refusal);
            }
        }

        // dotasset.py --quit. Refused while a scene, Prefab Mode or an editor window has unsaved changes, unless forced:
        // EditorApplication.Exit drops the first two without asking, and waits in a dialog for a window. It saves unsaved
        // assets, so one whose file was changed on disk refuses too, and a forced quit keeps the file.
        // Every caller waiting gets the same answer: the editor closes when one of them forces it or nothing is unsaved.
        static void HandleQuitRequest()
        {
            List<string> requests = Requests(TaskQueueProtocol.QuitRequest);
            if (requests.Count == 0)
            {
                return;
            }
            bool force = false;
            foreach (string requestPath in requests)
            {
                JObject request;
                string error;
                force |= Json.TryReadFile(requestPath, out request, out error) && Json.LooseBool(request, "Force", false);
                TryDelete(requestPath);
            }
            if (force)
            {
                UnsavedWindows.Discard();
                HostRefresh.DropUnsavedOverChanged();
            }
            string refusal = force ? null : UnsavedWork("quit", true);
            bool answered = false;
            foreach (string requestPath in requests)
            {
                try
                {
                    Json.WriteFile(ResultOf(requestPath), new JObject
                    {
                        ["Quit"] = refusal == null,
                        ["Error"] = refusal,
                    });
                    answered = true;
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning("[DotAsset] could not answer the quit request: " + e.Message);
                }
            }
            if (!answered)
            {
                return;
            }
            if (refusal != null)
            {
                UnityEngine.Debug.LogWarning("[DotAsset] quit request refused: " + refusal);
                return;
            }
            UnityEngine.Debug.Log("[DotAsset] closing the editor on request" + (force ? ", unsaved changes discarded" : string.Empty));
            TryDelete(AlivePath);
            EditorApplication.Exit((int)ExitCode.Success);
        }

        // Only a quit closes the editor windows and saves assets, another scene leaves them as they are.
        internal static string UnsavedWork(string action, bool quit = false)
        {
            var dirty = new List<string>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (scene.isDirty)
                {
                    dirty.Add(string.IsNullOrEmpty(scene.path) ? "an Untitled scene" : scene.path);
                }
            }
            UnityEditor.SceneManagement.PrefabStage stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.scene.isDirty)
            {
                dirty.Add(stage.assetPath + " in Prefab Mode");
            }
            if (quit)
            {
                dirty.AddRange(UnsavedWindows.Names());
            }
            var reasons = new List<string>();
            if (dirty.Count > 0)
            {
                reasons.Add("unsaved changes in " + string.Join(", ", dirty) + ". Save them first, or " + action + " with --force to discard them");
            }
            List<string> changed = quit ? HostRefresh.UnsavedOverChanged() : new List<string>();
            if (changed.Count > 0)
            {
                reasons.Add("unsaved changes in files that were changed on disk, which closing would write over: " + string.Join(", ", changed)
                    + ". Quit with --force to keep the files on disk");
            }
            return reasons.Count == 0 ? null : string.Join(". ", reasons);
        }

        // True once the ExpiresUnix (seconds since 1970, UTC) of a task or request has passed. The wrapper sets it to its
        // own timeout plus a margin. One without it, from an older wrapper, never expires.
        public static bool IsExpired(JObject task, double nowUnix)
        {
            JToken expires = Json.Get(task, "ExpiresUnix");
            if (expires == null || (expires.Type != JTokenType.Integer && expires.Type != JTokenType.Float))
            {
                return false;
            }
            return nowUnix > (double)expires;
        }

        static string NextPending()
        {
            try
            {
                if (!Directory.Exists(PendingDir))
                {
                    return null;
                }
                return new DirectoryInfo(PendingDir).GetFiles("*.json")
                    .OrderBy(f => f.CreationTimeUtc)
                    .Select(f => f.FullName)
                    .FirstOrDefault();
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Refreshes for the task and leaves it pending, or runs it. The refresh may import, compile and reload the domain,
        // the ticks after it wait for that and then find the task again.
        internal static void Take(string pendingPath, bool headless)
        {
            string id = Path.GetFileNameWithoutExtension(pendingPath);
            JObject task;
            string unread;
            string held = null;
            var step = HostRefresh.Step.Skip;
            // ProcessTask answers a task that is unreadable or expired.
            if (Json.TryReadFile(pendingPath, out task, out unread) && !IsExpired(task, NowUnix()))
            {
                step = HostRefresh.Before(id, task, headless, out held);
            }
            if (step == HostRefresh.Step.Refresh)
            {
                HostRefresh.Refresh(id);
                return;
            }
            ProcessTask(pendingPath, held, step == HostRefresh.Step.Refuse);
        }

        static double NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        }

        // notRefreshed says why files written to disk were not imported first, null when nothing stood in the way.
        static void ProcessTask(string pendingPath, string notRefreshed, bool refuse)
        {
            string id = Path.GetFileNameWithoutExtension(pendingPath);
            string processingPath = DotAssetPaths.Combine(ProcessingDir, id + ".json");
            string donePath = DotAssetPaths.Combine(DoneDir, id + ".json");
            try
            {
                File.Move(pendingPath, processingPath);
            }
            catch (Exception)
            {
                // The wrapper withdrew it, or the file is still being written. Try again next scan.
                return;
            }

            JObject task;
            string error;
            if (!Json.TryReadFile(processingPath, out task, out error))
            {
                WriteDone(donePath, Refusal(null, error));
                TryDelete(processingPath);
                return;
            }

            string runName = Json.Str(task, "RunName");
            if (IsExpired(task, NowUnix()))
            {
                // The wrapper stopped waiting long ago, a run now would write with nobody watching.
                UnityEngine.Debug.LogWarning("[DotAsset] " + (runName ?? "a task") + " expired before the editor took it, not run (task " + id + ")");
                WriteDone(donePath, Refusal(runName, "expired before the editor took it, the wrapper had stopped waiting. Nothing was written, rerun it if still wanted"));
                TryDelete(processingPath);
                return;
            }
            if (refuse)
            {
                WriteDone(donePath, Refusal(runName, notRefreshed));
                TryDelete(processingPath);
                return;
            }
            var assets = new List<string>();
            var assetsToken = Json.Get(task, "Assets") as JArray;
            if (assetsToken != null)
            {
                // Json.Str-style reading: a number or object in the list must not throw before a result is written.
                assets.AddRange(assetsToken.Select(t => t.Type == JTokenType.String ? (string)t : t.ToString(Newtonsoft.Json.Formatting.None)).Where(s => !string.IsNullOrEmpty(s)));
            }
            string extra = Json.Str(task, "ExtraArgs", string.Empty);

            RunResult result;
            SceneSession.SavedOpenScenes.Clear();
            RunJournal.TaskId = id;
            RunJournal.Caller = Json.Str(task, "Caller");
            try
            {
                result = RunDispatcher.Run(runName, assets, extra, !Application.isBatchMode,
                    notRefreshed == null ? UnsavedWindows.LostInRefresh() : "files written to disk were not imported before this run: " + notRefreshed);
            }
            catch (Exception e)
            {
                result = Refusal(runName, "the run threw before it could report: " + e.Message);
                result.ExitCode = (int)ExitCode.Failed;
                // The journal close and the rollback run outside the run's own try, so files may be written.
                if (Groups.CouldWrite(runName, extra))
                {
                    result.Outcome = "unknown";
                }
            }
            finally
            {
                RunJournal.TaskId = null;
                RunJournal.Caller = null;
            }
            // Report the run only after Unity's own follow-up on the open scenes it saved, see SceneSettle. The result
            // waits on disk, so a domain reload in the meantime still reports it (SweepStaleProcessing). The settle
            // ends on a later update at the earliest, after this file is written.
            if (SceneSettle.Begin(result, settled =>
            {
                WriteDone(donePath, settled);
                TryDelete(SettlingPath(processingPath));
                TryDelete(processingPath);
            }))
            {
                WriteDone(SettlingPath(processingPath), result);
                return;
            }
            WriteDone(donePath, result);
            TryDelete(processingPath);
        }

        // The result of a run still settling, next to its task in processing/. Not *.json, so it is never taken for a task.
        static string SettlingPath(string processingPath)
        {
            return Path.ChangeExtension(processingPath, ".settling");
        }

        static RunResult Refusal(string runName, string error)
        {
            return new RunResult
            {
                RunName = runName,
                ExitCode = (int)ExitCode.Refused,
                Error = error,
                Summary = (runName ?? "task") + " refused: " + error,
                Errors = 1,
                Lines = new List<string> { "E " + error },
            };
        }

        static void WriteDone(string path, RunResult result)
        {
            try
            {
                Json.WriteFile(path, result.ToJson());
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError("[DotAsset] could not write " + path + ": " + e.Message);
            }
        }

        // A task left in processing/ means the editor stopped in the middle of it. Report it instead of rerunning it.
        // One that finished and was settling when the domain reloaded reports its own result. One whose result was
        // written just before the editor stopped keeps that result.
        static void SweepStaleProcessing()
        {
            foreach (string file in Directory.GetFiles(ProcessingDir, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                string donePath = DotAssetPaths.Combine(DoneDir, id + ".json");
                if (File.Exists(donePath))
                {
                    TryDelete(SettlingPath(file));
                    TryDelete(file);
                    continue;
                }
                JObject settled;
                string unread;
                if (Json.TryReadFile(SettlingPath(file), out settled, out unread))
                {
                    var lines = Json.Get(settled, "Lines") as JArray;
                    if (lines != null)
                    {
                        List<string> all = lines.Select(l => (string)l).ToList();
                        string summary = Json.Str(settled, "Summary");
                        int warnings = Json.LooseInt(settled, "Warnings", 0);
                        RunDispatcher.AddLate(all, new[] { "W Unity reloaded before the run settled. Check the scenes it saved for unsaved changes" },
                            ref summary, ref warnings, Json.Str(settled, "LogFile"));
                        settled["Lines"] = new JArray(all.Cast<object>().ToArray());
                        settled["Summary"] = summary;
                        settled["Warnings"] = warnings;
                    }
                    try
                    {
                        Json.WriteFile(donePath, settled);
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogError("[DotAsset] could not write " + donePath + ": " + e.Message);
                    }
                    TryDelete(SettlingPath(file));
                    TryDelete(file);
                    continue;
                }
                JObject task;
                string error;
                bool read = Json.TryReadFile(file, out task, out error);
                string runName = read ? Json.Str(task, "RunName") : null;
                var result = Refusal(runName, "the editor stopped while this task was running. Check the targets before rerunning, a write may have reached disk");
                result.ExitCode = (int)ExitCode.Failed;
                // An unreadable task may have been anything, a writing run too.
                if (!read || Groups.CouldWrite(runName, Json.Str(task, "ExtraArgs", string.Empty)))
                {
                    result.Outcome = "unknown";
                }
                // Start recovered its journal just before, under this task's id.
                string journal = RunJournal.InterruptedOf(id);
                if (journal != null)
                {
                    result.Lines.Add("W its journal " + journal + " was recovered. Undo with: UndoRun --args \"-run=" + journal
                        + " -apply\", not -run=last, which may name a later run");
                    result.Warnings++;
                    result.LogFile = RunDispatcher.WriteLogFile(runName, result);
                }
                WriteDone(donePath, result);
                TryDelete(file);
            }
        }

        static void DeleteOldDone()
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var f in new DirectoryInfo(DoneDir).GetFiles("*.json"))
            {
                if (f.LastWriteTimeUtc < cutoff)
                {
                    TryDelete(f.FullName);
                }
            }
        }

        static void WriteHeartbeat()
        {
            string state = CurrentState();
            lastState = state;
            try
            {
                Directory.CreateDirectory(QueueRoot);
                string tmp = AlivePath + ".tmp";
                File.WriteAllText(tmp, Heartbeat(state), new UTF8Encoding(false));
                if (File.Exists(AlivePath))
                {
                    File.Replace(tmp, AlivePath, null);
                }
                else
                {
                    File.Move(tmp, AlivePath);
                }
            }
            catch (Exception)
            {
                // A reader had the file open. The next heartbeat retries.
            }
        }

        static void OnBeforeReload()
        {
            // Keep .alive across a domain reload, the wrapper sees State=reloading and keeps waiting.
            ready = false;
            lastState = "reloading";
            try
            {
                File.WriteAllText(AlivePath, Heartbeat(lastState), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        static string Heartbeat(string state)
        {
            var alive = new JObject
            {
                ["Pid"] = Process.GetCurrentProcess().Id,
                ["State"] = state,
                ["UnityVersion"] = Application.unityVersion,
                ["DotAssetVersion"] = DotAssetVersion.Version,
                ["ProjectPath"] = DotAssetPaths.ProjectRoot,
                ["Served"] = Application.isBatchMode,
                ["UpdatedUtc"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            };
            return alive.ToString(Newtonsoft.Json.Formatting.None);
        }

        static void OnQuitting()
        {
            TryDelete(AlivePath);
        }

        static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }

        // For the window.
        public static string State
        {
            get { return CurrentState(); }
        }

        public static int PendingCount
        {
            get
            {
                try
                {
                    return Directory.Exists(PendingDir) ? Directory.GetFiles(PendingDir, "*.json").Length : 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }
    }
}
