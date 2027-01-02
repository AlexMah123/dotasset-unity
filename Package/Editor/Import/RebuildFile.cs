using System;
using System.IO;
using UnityEditor;

namespace DotAsset
{
    // The two file steps of CreateAsset -rebuild: the new asset is made aside, then its text replaces the old file.
    internal static class RebuildFile
    {
        // Has save write a new asset at a path with that file name, in a folder that is gone again afterwards. The journal
        // keeps none of it. save returns why it could not, or null.
        public static bool Aside(string file, string what, Func<string, string> save, out string error)
        {
            error = null;
            RunJournal journal = RunJournal.Current;
            RunJournal.Current = null;
            string folder = null;
            try
            {
                folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "DotAssetRebuild" + Guid.NewGuid().ToString("N")));
                if (string.IsNullOrEmpty(folder))
                {
                    error = "Unity could not make a folder under Assets to build the " + what + " in";
                    return false;
                }
                error = save(folder + "/" + file);
                return error == null;
            }
            catch (Exception e)
            {
                error = "Unity could not save the new " + what + ": " + e.Message;
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
                RunJournal.Current = journal;
            }
        }

        // Puts text in place of the file at path in one step, journaled, and imports it. changed is false when same says
        // that the file holds it already. When loads then says no, the old file comes back.
        public static bool Overwrite(string path, string text, Func<string, bool> same, Func<bool> loads, string what, out bool changed, out string error)
        {
            changed = false;
            error = null;
            string absolute = DotAssetPaths.Absolute(path);
            byte[] old;
            try
            {
                old = File.ReadAllBytes(absolute);
                if (same(File.ReadAllText(absolute).Replace("\r\n", "\n")))
                {
                    return true;
                }
                if (!RunContext.TryKeep(path, out error))
                {
                    return false;
                }
                DotAssetPaths.ReplaceText(absolute, text);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = e.Message;
                return false;
            }
            changed = true;
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            if (!loads())
            {
                DotAssetPaths.ReplaceFile(absolute, tmp => File.WriteAllBytes(tmp, old));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                error = "Unity could not import the new " + what + ", the old one is back";
                return false;
            }
            return true;
        }
    }
}
