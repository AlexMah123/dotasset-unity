using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // AuditMissingReference -deep reads the files twice and, for a clip, indexes the project's references. The headless
    // "progress done/total" lines, which an agent reads as how far the run is, go through once.
    public sealed class AuditProgressTests : RunFixture
    {
        [Test]
        public void ADeepAuditCountsFromStartToEndOnce()
        {
            Many();
            Once(Run("AuditMissingReference", "-deep", Folder));
        }

        // The audits inside AuditAll each count for themselves, the run counts once.
        [Test]
        public void AllAuditsCountFromStartToEndOnce()
        {
            Many();
            Once(Run("AuditAll", "-deep", Folder));
        }

        static void Many()
        {
            // The text pass reports every 100 files, so it takes more than that to see a second start.
            AssetDatabase.StartAssetEditing();
            try
            {
                for (int i = 0; i < 120; i++)
                {
                    AssetDatabase.CopyAsset(Red, Folder + "/Copy" + i + ".mat");
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
            var clip = new AnimationClip();
            clip.SetCurve("Nowhere", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0, 0, 1, 1));
            AssetDatabase.CreateAsset(clip, Folder + "/Move.anim");
        }

        static void Once(RunResult r)
        {
            string lines = string.Join("\n", r.Lines.ToArray());
            var progress = r.Lines.Select(l => Regex.Match(l, @"progress (\d+)/(\d+)")).Where(m => m.Success).ToList();
            string shown = string.Join(", ", progress.Select(m => m.Value).ToArray()) + "\n" + lines;
            Assert.IsNotEmpty(progress, shown);
            Assert.AreEqual(1, progress.Select(m => m.Groups[2].Value).Distinct().Count(), "one total: " + shown);
            var done = progress.Select(m => int.Parse(m.Groups[1].Value)).ToList();
            CollectionAssert.AreEqual(done.OrderBy(d => d).ToList(), done, shown);
            int total = int.Parse(progress[0].Groups[2].Value);
            Assert.GreaterOrEqual(done.Last() * 10 / total, 9, "it ends near the end: " + shown);
        }
    }
}
