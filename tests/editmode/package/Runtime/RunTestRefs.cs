using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotAsset.Tests
{
    // A component with [SerializeReference] fields, for the runs that follow them into prefabs, variants and scenes.
    public class RunTestRefs : MonoBehaviour, ISerializationCallbackReceiver
    {
        // The note of every RunTestRefs Unity loaded, to see which files a run opens.
        public static readonly List<string> Loaded = new List<string>();

        [SerializeReference] public RunTestEffect item;
        [SerializeReference] public List<RunTestEffect> items = new List<RunTestEffect>();
        public string note;

        public void OnBeforeSerialize()
        {
        }

        public void OnAfterDeserialize()
        {
            lock (Loaded)
            {
                Loaded.Add(note);
            }
        }
    }

    [Serializable]
    public abstract class RunTestEffect
    {
        public int x;
        public string label;
    }

    [Serializable]
    public class RunTestBurn : RunTestEffect
    {
    }

    [Serializable]
    public class RunTestFreeze : RunTestEffect
    {
    }

    // Its name starts with that of another class.
    [Serializable]
    public class RunTestFreezeLong : RunTestEffect
    {
    }

    public class RunTestOuter
    {
        [Serializable]
        public class Inner : RunTestEffect
        {
        }
    }

    [Serializable]
    public class RunTestPayload
    {
        public int amount;
    }

    [Serializable]
    public class RunTestBox<T> : RunTestEffect
    {
        public T held;
    }

    [Serializable]
    public class RunTestPair<TFirst, TSecond> : RunTestEffect
    {
        public TFirst first;
        public TSecond second;
    }

    // Data saved as RunTestMovedOld loads as this without a rename.
    [Serializable]
    [UnityEngine.Scripting.APIUpdating.MovedFrom(false, null, null, "RunTestMovedOld")]
    public class RunTestMovedNew : RunTestEffect
    {
    }
}

// In no namespace.
[Serializable]
public class RunTestGlobalEffect : DotAsset.Tests.RunTestEffect
{
}
