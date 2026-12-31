using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Rule R6: a curve whose path no object that plays the clip has, after a GameObject under an Animator was renamed or
    // moved. The players are the Animators (through controllers and override controllers) and Animations of every prefab
    // and scene. Only a path that none of them has is reported: a clip shared by several objects often animates parts
    // some of them lack.
    // Without an answer there is no issue: a humanoid clip, a clip nobody plays, one that a Timeline, an asset or a
    // script's field uses too, a player without children (they come at runtime) or with an optimized hierarchy.
    sealed class ClipPaths
    {
        sealed class Player
        {
            public string Where;
            public string Source;
            // As Key() names them: opening a scene can unload the objects.
            public HashSet<string> Clips;
            public HashSet<string> Paths;

            // Its objects are not all in the file.
            public bool Unknown;
        }

        readonly RunContext ctx;
        readonly AuditReport report;
        readonly Dictionary<string, List<Player>> players = new Dictionary<string, List<Player>>();
        Dictionary<string, List<string>> index;

        // Shown in place of a count while the references are indexed, the audit keeps its own.
        readonly Action indexing;

        public ClipPaths(RunContext ctx, AuditReport report, Action indexing)
        {
            this.ctx = ctx;
            this.report = report;
            this.indexing = indexing;
        }

        public void Check(IEnumerable<string> files)
        {
            foreach (string file in files.Where(f => AssetScan.HasExtension(f, ".anim", ".controller", ".asset")))
            {
                var clips = AssetDatabase.LoadAllAssetsAtPath(file).OfType<AnimationClip>().Where(c => !c.isHumanMotion)
                    .Select(c => new { Key = Key(c), Name = c.name, Paths = PathsOf(c) }).Where(c => c.Paths.Count > 0).ToList();
                foreach (var clip in clips)
                {
                    CheckClip(file, clip.Key, clip.Name, clip.Paths);
                }
            }
        }

        static string Key(AnimationClip clip)
        {
            string guid;
            long id;
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out guid, out id);
            return AssetDatabase.GetAssetPath(clip) + "|" + id;
        }

        static SortedSet<string> PathsOf(AnimationClip clip)
        {
            return new SortedSet<string>(AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip))
                .Select(b => b.path).Where(p => !string.IsNullOrEmpty(p)), StringComparer.Ordinal);
        }

        void CheckClip(string file, string clip, string name, SortedSet<string> dead)
        {
            // Built on the first clip that needs it, a project without clips pays nothing.
            index = index ?? AssetScan.Referencers(new[] { "Assets" }.Concat(AssetScan.WritablePackages()), ctx, indexing);
            var holders = new HashSet<string>(StringComparer.Ordinal);
            if (!Holders(file, new HashSet<string>(StringComparer.Ordinal), holders))
            {
                return;
            }
            // Instances and variants of a holder may have objects of their own.
            var all = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(holders);
            while (queue.Count > 0)
            {
                string holder = queue.Dequeue();
                if (all.Add(holder))
                {
                    foreach (string r in AssetScan.ReferencersOf(index, holder).Where(IsHolder))
                    {
                        queue.Enqueue(r);
                    }
                }
            }
            var seen = new List<string>();
            // Scenes last, they have to be opened.
            foreach (string holder in all.OrderBy(IsScene).ThenBy(h => h, StringComparer.Ordinal))
            {
                foreach (Player player in PlayersIn(holder).Where(p => p.Clips.Contains(clip)))
                {
                    if (player.Unknown)
                    {
                        return;
                    }
                    dead.ExceptWith(player.Paths);
                    seen.Add(player.Where);
                }
                if (dead.Count == 0)
                {
                    return;
                }
            }
            if (seen.Count == 0)
            {
                return;
            }
            foreach (string path in dead)
            {
                JObject issue = report.Add("R6", "Warning", file, name + " animates " + path + ", which no object that plays the clip has: " + seen[0]
                    + (seen.Count > 1 ? " and " + (seen.Count - 1) + " more" : string.Empty));
                issue["Clip"] = name;
                issue["Path"] = path;
                issue["Players"] = new JArray(seen.Cast<object>().ToArray());
            }
        }

        // The prefabs and scenes that name the asset, directly or through a controller. False when something else uses it
        // that may play it on an object not known here.
        bool Holders(string asset, HashSet<string> visited, HashSet<string> holders)
        {
            if (!visited.Add(asset))
            {
                return true;
            }
            foreach (string user in AssetScan.ReferencersOf(index, asset))
            {
                if (AssetScan.HasExtension(user, ".controller", ".overrideController"))
                {
                    if (!Holders(user, visited, holders))
                    {
                        return false;
                    }
                }
                else if (IsHolder(user) && PlayersIn(user).Any(p => Uses(p, asset)))
                {
                    holders.Add(user);
                }
                else
                {
                    return false;
                }
            }
            return true;
        }

        static bool Uses(Player player, string asset)
        {
            return player.Source == asset || (player.Source == null && player.Clips.Any(c => c.StartsWith(asset + "|", StringComparison.Ordinal)));
        }

        static bool IsScene(string path)
        {
            return AssetScan.HasExtension(path, ".unity");
        }

        static bool IsHolder(string path)
        {
            return AssetScan.HasExtension(path, ".prefab", ".unity");
        }

        List<Player> PlayersIn(string holder)
        {
            List<Player> found;
            if (players.TryGetValue(holder, out found))
            {
                return found;
            }
            found = new List<Player>();
            players.Add(holder, found);
            if (IsScene(holder))
            {
                ComponentAudit.WithScene(ctx, holder, roots =>
                {
                    foreach (GameObject root in roots)
                    {
                        Add(root, holder, found);
                    }
                });
                return found;
            }
            var prefab = AssetDatabase.LoadMainAssetAtPath(holder) as GameObject;
            if (prefab != null)
            {
                Add(prefab, holder, found);
            }
            return found;
        }

        static void Add(GameObject root, string holder, List<Player> found)
        {
            foreach (Animator animator in root.GetComponentsInChildren<Animator>(true))
            {
                RuntimeAnimatorController controller = animator.runtimeAnimatorController;
                if (controller == null)
                {
                    continue;
                }
                var importer = animator.avatar == null ? null : AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(animator.avatar)) as ModelImporter;
                found.Add(NewPlayer(animator, holder, AssetDatabase.GetAssetPath(controller), ClipsOf(controller), importer != null && importer.optimizeGameObjects));
            }
            foreach (Animation animation in root.GetComponentsInChildren<Animation>(true))
            {
                found.Add(NewPlayer(animation, holder, null, AnimationUtility.GetAnimationClips(animation.gameObject), false));
            }
        }

        static Player NewPlayer(Component component, string holder, string source, IEnumerable<AnimationClip> clips, bool optimized)
        {
            Transform top = component.transform;
            return new Player
            {
                Where = HierarchyPath.Of(component.gameObject) + " in " + holder,
                Source = source,
                Clips = new HashSet<string>(clips.Where(c => c != null).Select(Key)),
                Paths = new HashSet<string>(top.GetComponentsInChildren<Transform>(true).Select(t => AnimationUtility.CalculateTransformPath(t, top)), StringComparer.Ordinal),
                Unknown = optimized || top.childCount == 0,
            };
        }

        // What the controller plays, an override controller's replacements in place of the clips they replace.
        static IEnumerable<AnimationClip> ClipsOf(RuntimeAnimatorController controller)
        {
            var replaced = controller as AnimatorOverrideController;
            if (replaced == null)
            {
                return controller.animationClips;
            }
            if (replaced.runtimeAnimatorController == null)
            {
                return new AnimationClip[0];
            }
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            replaced.GetOverrides(pairs);
            return pairs.Select(p => p.Value != null ? p.Value : p.Key);
        }
    }
}
