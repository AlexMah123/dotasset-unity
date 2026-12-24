using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace DotAsset.Tests
{
    // A queued task whose wrapper stopped waiting is refused at claim instead of run.
    public sealed class TaskExpiryTests
    {
        [Test]
        public void ExpiresOnlyOncePastItsTime()
        {
            var task = new JObject { ["RunName"] = "EditMaterial", ["ExpiresUnix"] = 1000.5 };
            Assert.IsFalse(TaskQueue.IsExpired(task, 1000));
            Assert.IsTrue(TaskQueue.IsExpired(task, 1001));
            task["ExpiresUnix"] = 1000;
            Assert.IsTrue(TaskQueue.IsExpired(task, 1000.1), "a whole number works too");
        }

        [Test]
        public void TaskWithoutExpiryNeverExpires()
        {
            Assert.IsFalse(TaskQueue.IsExpired(new JObject { ["RunName"] = "EditMaterial" }, double.MaxValue), "an older wrapper's task");
            Assert.IsFalse(TaskQueue.IsExpired(new JObject { ["ExpiresUnix"] = "soon" }, double.MaxValue), "not a number");
        }

        // L-11: a request left by a killed wrapper closed the next editor that started.
        [TestCase(TaskQueueProtocol.QuitRequest)]
        [TestCase(TaskQueueProtocol.OpenSceneRequest)]
        public void ALeftOverRequestIsDeletedUnanswered(string kind)
        {
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.IsTrue(Taken(kind, now + 60, DateTime.UtcNow), "a caller still waits for it");
            Assert.IsTrue(Taken(kind, null, DateTime.UtcNow), "an older wrapper sends no expiry");
            Assert.IsFalse(Taken(kind, now - 60, DateTime.UtcNow), "expired");
            Assert.IsFalse(Taken(kind, now + 60, DateTime.UtcNow.AddDays(-1)), "sent to an editor before this one");
            Assert.IsFalse(Taken(kind, null, DateTime.UtcNow.AddDays(-1)), "sent to an editor before this one, by an older wrapper");
        }

        // Whether the queue hands the request on. One it does not must be gone, without an answer.
        static bool Taken(string kind, double? expires, DateTime written)
        {
            string root = DotAssetPaths.Combine(DotAssetPaths.ProjectRoot, TaskQueueProtocol.QueueRelative);
            Directory.CreateDirectory(root);
            string stem = DotAssetPaths.Combine(root, kind + "." + Guid.NewGuid().ToString("N"));
            string request = stem + TaskQueueProtocol.RequestSuffix;
            var body = new JObject { ["Force"] = false };
            if (expires != null)
            {
                body["ExpiresUnix"] = expires;
            }
            File.WriteAllText(request, body.ToString());
            File.SetLastWriteTimeUtc(request, written);
            try
            {
                bool taken = TaskQueue.Requests(kind).Any(r => Path.GetFileName(r) == Path.GetFileName(request));
                Assert.AreEqual(taken, File.Exists(request), "the request file");
                Assert.IsFalse(File.Exists(stem + TaskQueueProtocol.ResultSuffix), "nobody reads an answer");
                return taken;
            }
            finally
            {
                File.Delete(request);
            }
        }
    }
}
