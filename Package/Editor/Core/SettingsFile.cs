using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // One settings file under ProjectSettings/, written on its own. Unity keeps the object of such a file in memory and
    // no AssetDatabase save writes it, so a change goes to a copy loaded from the file, the copy is saved over the file,
    // and its values are copied into the live object. File and memory change together or not at all.
    internal static class SettingsFile
    {
        public const string Folder = "ProjectSettings/";
        public const string BuildSettings = Folder + "EditorBuildSettings.asset";
        const string Player = Folder + "ProjectSettings.asset";

        // An .asset directly under ProjectSettings/. Nothing deeper: those files belong to packages.
        public static bool Is(string path)
        {
            return path != null && path.StartsWith(Folder, StringComparison.Ordinal) && path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)
                && path.IndexOfAny(new[] { '/', '\\', ':' }, Folder.Length) < 0;
        }

        // The object Unity works with, null when it does not load the file as an asset (PackageManagerSettings.asset).
        public static Object Live(string path)
        {
            return Is(path) ? AssetDatabase.LoadAllAssetsAtPath(path).FirstOrDefault(o => o != null) : null;
        }

        public static bool IsDirty(string path)
        {
            Object live = Live(path);
            return live != null && EditorUtility.IsDirty(live);
        }

        // Marked as changed with the values of the file. Unity 6000.7 does that to the quality settings of a URP project.
        public static bool IsAsOnDisk(Object live, string path)
        {
            if (!Is(path))
            {
                return false;
            }
            Object copy = null;
            try
            {
                copy = Load(path);
                if (copy.GetType() != live.GetType())
                {
                    return false;
                }
                SerializedProperty a = new SerializedObject(live).GetIterator();
                SerializedProperty b = new SerializedObject(copy).GetIterator();
                while (a.Next(true))
                {
                    // Value by value: a block that refers to an asset is never equal as a whole. The flags say how the
                    // object was loaded.
                    if (!b.Next(true) || a.propertyPath != b.propertyPath
                        || (!a.hasChildren && a.propertyPath != "m_ObjectHideFlags" && !SerializedProperty.DataEquals(a, b)))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                // Gone, held by another program, or not read as one object.
                return false;
            }
            finally
            {
                Drop(copy);
            }
        }

        // A copy read from the file. Hand it to Drop when done. Unity reads it from a second file: it can still have the
        // settings file open as it was before a replacement, by an undo or another program, and then logs assertions.
        public static Object Load(string path)
        {
            string tmp = FileUtil.GetUniqueTempPathInProject() + ".asset";
            string abs = DotAssetPaths.Absolute(tmp);
            File.WriteAllBytes(abs, File.ReadAllBytes(DotAssetPaths.Absolute(path)));
            Object[] loaded = InternalEditorUtility.LoadSerializedFileAndForget(tmp) ?? new Object[0];
            try
            {
                File.Delete(abs);
            }
            catch (IOException)
            {
                // Held for a moment, by a virus scanner. Unity clears Temp when it closes.
            }
            if (loaded.Length == 1 && loaded[0] != null)
            {
                return loaded[0];
            }
            foreach (Object o in loaded)
            {
                Drop(o);
            }
            throw new IOException("Unity could not read " + path + " as one settings object");
        }

        public static void Drop(Object copy)
        {
            if (copy != null)
            {
                Object.DestroyImmediate(copy, true);
            }
        }

        // Saves copy over the file and gives live its values. changes are the {"Property"} entries that must hold in
        // live afterwards. Drops copy. Throws with the file and live as they were.
        public static void Apply(Object copy, Object live, string path, IEnumerable<JObject> changes)
        {
            byte[] before = File.ReadAllBytes(DotAssetPaths.Absolute(path));
            WriteThenAdopt(copy, live, path, before, tmp =>
            {
                // One left by a crash must not pass for the new file: Unity writes nothing over a held file and may not
                // say so.
                File.Delete(tmp);
                InternalEditorUtility.SaveToSerializedFileAndForget(new[] { copy }, DotAssetPaths.ToProjectRelative(tmp), IsText(before));
                if (!File.Exists(tmp))
                {
                    throw new IOException("Unity did not write " + path);
                }
            }, () => Adopt(copy, live, path, changes));
        }

        // Puts the bytes of a journal's backup back, in memory too.
        public static void Restore(string backup, string path)
        {
            string abs = DotAssetPaths.Absolute(path);
            byte[] before = File.Exists(abs) ? File.ReadAllBytes(abs) : null;
            // Bytes, not a file copy: the backup may carry a read-only attribute.
            WriteThenAdopt(null, Live(path), path, before, tmp => File.WriteAllBytes(tmp, File.ReadAllBytes(backup)), () => Reload(path));
        }

        // Gives the live object the values the file has.
        public static void Reload(string path)
        {
            Object copy = Load(path);
            try
            {
                Adopt(copy, Live(path), path, null);
            }
            finally
            {
                Drop(copy);
            }
        }

        // Writes the live object to its file, for a change made through Unity's API.
        public static void SaveLive(string path)
        {
            Object live = Live(path);
            Object copy = Load(path);
            try
            {
                EditorUtility.CopySerialized(live, copy);
                Apply(copy, live, path, null);
            }
            finally
            {
                Drop(copy);
            }
        }

        // The input backend in use, which Unity switches only when it starts. -1 when this version has no such setting.
        public static int InputHandler()
        {
            Object live = Live(Player);
            SerializedProperty handler = live == null ? null : new SerializedObject(live).FindProperty("activeInputHandler");
            return handler == null ? -1 : handler.intValue;
        }

        public const string InputHandlerNote = "activeInputHandler changed, the editor must restart before the new input backend is used";

        // writeTmp makes the file that then replaces this one in one step. Drops copy, given or null,
        // before the import: Unity logs an error when it imports the file while a copy is loaded next to live.
        static void WriteThenAdopt(Object copy, Object live, string path, byte[] before, Action<string> writeTmp, Action adopt)
        {
            string abs = DotAssetPaths.Absolute(path);
            bool adopting = false;
            try
            {
                DotAssetPaths.ReplaceFile(abs, writeTmp);
                adopting = true;
                adopt();
            }
            catch (Exception e)
            {
                try
                {
                    if (before != null && !(File.Exists(abs) && File.ReadAllBytes(abs).SequenceEqual(before)))
                    {
                        DotAssetPaths.ReplaceFile(abs, tmp => File.WriteAllBytes(tmp, before));
                    }
                    Drop(copy);
                    if (adopting && live != null)
                    {
                        Reload(path);
                        Seen(path);
                    }
                }
                catch (Exception back)
                {
                    throw new IOException(e.Message + ". " + path + " could not be put back: " + back.Message, e);
                }
                throw;
            }
            Drop(copy);
            Seen(path);
        }

        // The import does not load the file, but Unity takes note of its new time. Without it the next Refresh loads the
        // file over whatever was changed in the editor since, in the Project Settings window or by an undo.
        static void Seen(string path)
        {
            AssetDatabase.ImportAsset(path);
        }

        // Unity only logs a copy it could not make, so the values are compared. live is clean afterwards: the file has them.
        static void Adopt(Object copy, Object live, string path, IEnumerable<JObject> changes)
        {
            if (live == null || live.GetType() != copy.GetType())
            {
                throw new InvalidOperationException("Unity has no loaded object for " + path);
            }
            EditorUtility.CopySerialized(copy, live);
            EditorUtility.ClearDirty(live);
            var wanted = new SerializedObject(copy);
            var now = new SerializedObject(live);
            foreach (JObject change in changes ?? new JObject[0])
            {
                string property = (string)change["Property"];
                SerializedProperty a = wanted.FindProperty(property);
                SerializedProperty b = now.FindProperty(property);
                if ((a == null) != (b == null) || (a != null && ValueCodec.FirstDifference(a, b) != null))
                {
                    throw new InvalidOperationException("Unity did not take the new " + property + " of " + path);
                }
            }
        }

        static bool IsText(byte[] file)
        {
            return file.Length >= 5 && file[0] == '%' && file[1] == 'Y' && file[2] == 'A' && file[3] == 'M' && file[4] == 'L';
        }
    }
}
