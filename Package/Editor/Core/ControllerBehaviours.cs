using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // The behaviours of a controller's states and state machines as the file lists them. Unity drops a link to one
    // whose script is missing when it loads the file, so every save it makes loses the link. The object itself stays.
    static class ControllerBehaviours
    {
        static readonly Regex List = new Regex(@"^  m_StateMachineBehaviours:\r?\n((?:  - \{fileID: -?\d+\}\r?\n)+)", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex FileId = new Regex(@"-?\d+", RegexOptions.Compiled);

        // The behaviours the text lists for a state or state machine, in order.
        public static List<long> Listed(string text, Object owner)
        {
            string guid;
            long id;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(owner, out guid, out id))
            {
                return new List<long>();
            }
            // 1102 is a state, 1107 a state machine.
            Match header = Regex.Match(text, "^--- !u!110[27] &" + id.ToString(CultureInfo.InvariantCulture) + "\\r?$", RegexOptions.Multiline);
            if (!header.Success)
            {
                return new List<long>();
            }
            int end = text.IndexOf("\n--- ", header.Index + header.Length, System.StringComparison.Ordinal);
            string body = text.Substring(header.Index, (end < 0 ? text.Length : end + 1) - header.Index);
            return FileId.Matches(List.Match(body).Groups[1].Value).Cast<Match>().Select(m => long.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        }

        // The warning of a run that saves path, null when the save loses no link. Asked before the save, which takes the
        // links out of the file. error says why the file cannot be read, a target fails with it: nobody could say what
        // the save would lose.
        public static string SaveWarning(string path, out string error)
        {
            error = null;
            string warning = null;
            try
            {
                DotAssetPaths.RetryWhileHeld(() => warning = LostLinks(path), null);
            }
            catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException)
            {
                error = "cannot read the file: " + e.Message;
            }
            return warning;
        }

        // The overrides of a synced layer are not dropped.
        static string LostLinks(string path)
        {
            if (!AssetScan.HasExtension(path, ".controller"))
            {
                return null;
            }
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller == null)
            {
                return null;
            }
            var missing = new HashSet<long>(MissingScripts.InAsset(path).Select(e => e.LocalId));
            if (missing.Count == 0)
            {
                return null;
            }
            string text = File.ReadAllText(DotAssetPaths.Absolute(path));
            var names = new List<string>();
            foreach (AnimatorControllerLayer layer in controller.layers)
            {
                if (layer.syncedLayerIndex < 0 && layer.stateMachine != null)
                {
                    Find(text, missing, layer.stateMachine, layer.name, names);
                }
            }
            return names.Count == 0 ? null : path + ": the save drops the link of " + string.Join(", ", names.ToArray())
                + ", to a behaviour whose script is missing. Unity drops it when it loads the file, UndoRun brings it back";
        }

        static void Find(string text, HashSet<long> missing, AnimatorStateMachine machine, string path, List<string> names)
        {
            if (Listed(text, machine).Any(missing.Contains))
            {
                names.Add(path);
            }
            foreach (ChildAnimatorState child in machine.states)
            {
                if (Listed(text, child.state).Any(missing.Contains))
                {
                    names.Add(path + "/" + child.state.name);
                }
            }
            foreach (ChildAnimatorStateMachine child in machine.stateMachines)
            {
                Find(text, missing, child.stateMachine, path + "/" + child.stateMachine.name, names);
            }
        }
    }
}
