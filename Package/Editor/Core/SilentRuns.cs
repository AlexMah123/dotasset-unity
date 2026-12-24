using System;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // A Unity without a window plays no sound: tests and pictures of a game run while somebody works at the computer.
    // DOTASSET_SILENT=1 mutes, which the wrapper sets for every Unity it starts without a window, 0 never does. Not
    // set, a -batchmode Unity is muted, so one the Unity CLI starts for tests is silent too.
    [InitializeOnLoad]
    internal static class SilentRuns
    {
        const string Variable = "DOTASSET_SILENT";

        // Where Unity saves the mute, for every project and editor of this user. Setting the mute writes it at once.
        const string Preference = "AudioMasterMute";

        static SilentRuns()
        {
            // An import worker plays nothing, and it belongs to an editor whose user may press the mute button meanwhile.
            if (!AssetDatabase.IsAssetImportWorkerProcess() && Wanted(Environment.GetEnvironmentVariable(Variable), Application.isBatchMode))
            {
                Mute();
            }
        }

        internal static bool Wanted(string value, bool batchMode)
        {
            return string.IsNullOrEmpty(value) ? batchMode : value == "1";
        }

        // Mutes this Unity alone. The preference goes back at once, or the user's next editor would start muted.
        internal static void Mute()
        {
            if (EditorUtility.audioMasterMute)
            {
                return;
            }
            bool saved = EditorPrefs.HasKey(Preference);
            bool value = EditorPrefs.GetBool(Preference, false);
            EditorUtility.audioMasterMute = true;
            if (saved)
            {
                EditorPrefs.SetBool(Preference, value);
            }
            else
            {
                EditorPrefs.DeleteKey(Preference);
            }
        }
    }
}
