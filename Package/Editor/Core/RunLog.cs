using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotAsset
{
    // The log of one run. Every line is kept for the result JSON and the run log file.
    // Headless: every line also goes to the Unity log, without stack traces.
    // In the editor: only warnings, errors and the summary reach the Console, the rest stays in the run log
    // and the DotAsset window.
    public sealed class RunLog
    {
        // The log of the run executing now, null otherwise. For a warning from code that has no run at hand.
        internal static RunLog Current { get; set; }

        public readonly List<string> Lines = new List<string>();
        public int Warnings { get; private set; }
        public int Errors { get; private set; }

        // Errors the run logged itself, as opposed to errors Unity logged while the run was going.
        public int OwnErrors { get; private set; }
        public string FirstError { get; private set; }
        public readonly List<string> ErrorMessages = new List<string>();

        readonly string prefix;
        readonly bool echoInfo;
        // Kept lines only, nothing reaches the Console or the Unity log.
        readonly bool quiet;

        public RunLog(string runName, bool inEditor)
        {
            prefix = "[DotAsset] " + runName + ": ";
            echoInfo = !inEditor;
        }

        RunLog()
        {
            quiet = true;
        }

        // A log for work that may be thrown away. Append puts its lines into the run's log when they count after all.
        internal static RunLog Aside()
        {
            return new RunLog();
        }

        // With a name, each line starts with it and the info lines are left out unless all is set.
        internal void Append(RunLog aside, string name = null, bool all = true)
        {
            string from = name == null ? string.Empty : name + ": ";
            int errors = 0;
            foreach (string line in aside.Lines)
            {
                const string engine = "[Unity] ";
                string text = line.Substring(2);
                bool fromUnity = text.StartsWith(engine, System.StringComparison.Ordinal);
                if (line[0] == 'E')
                {
                    text = aside.ErrorMessages[errors++];
                    if (fromUnity)
                    {
                        EngineError(from + text.Substring(engine.Length));
                    }
                    else
                    {
                        Error(from + text);
                    }
                }
                else if (line[0] == 'W' && fromUnity)
                {
                    EngineWarning(from + text.Substring(engine.Length));
                }
                else if (line[0] == 'W')
                {
                    Warn(from + text);
                }
                else if (all)
                {
                    Info(from + text);
                }
            }
        }

        public void Info(string message)
        {
            Lines.Add("I " + message);
            if (echoInfo)
            {
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}{1}", prefix, message);
            }
        }

        public void Warn(string message)
        {
            Warnings++;
            Lines.Add("W " + message);
            if (!quiet)
            {
                Debug.LogFormat(LogType.Warning, LogOption.NoStacktrace, null, "{0}{1}", prefix, message);
            }
        }

        public void Error(string message)
        {
            Errors++;
            OwnErrors++;
            if (FirstError == null)
            {
                FirstError = message;
            }
            ErrorMessages.Add(message);
            Lines.Add("E " + message);
            if (!quiet)
            {
                Debug.LogFormat(LogType.Error, LogOption.NoStacktrace, null, "{0}{1}", prefix, message);
            }
        }

        // Errors raised by Unity itself while a target is written, captured by the dispatcher's log hook.
        internal void EngineError(string message)
        {
            Errors++;
            if (FirstError == null)
            {
                FirstError = message;
            }
            ErrorMessages.Add("[Unity] " + message);
            Lines.Add("E [Unity] " + message);
        }

        internal void EngineWarning(string message)
        {
            // URP's jobs, the first time a headless Unity draws. Five lines of a thousand characters, and nobody can act on them.
            if (message.StartsWith("Compilation was requested for method `Unity.Jobs.", StringComparison.Ordinal)
                && message.Contains("[UnityEngine.Rendering.") && message.Contains("is not a known Burst entry point"))
            {
                return;
            }
            Warnings++;
            Lines.Add("W [Unity] " + message);
        }
    }
}
