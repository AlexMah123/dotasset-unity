using System;
using UnityEngine;

namespace DotAsset.Tests
{
    // Values too long or too deep for a dry run's plan, on a component. HiddenChangeTests changes what the plan cuts off.
    public class RunTestHidden : MonoBehaviour
    {
        public RunTestHiddenData data = new RunTestHiddenData();
        public Transform hand;
        public Transform[] hands;

        void OnValidate()
        {
            data.Limit();
        }
    }

    [Serializable]
    public class RunTestHiddenData
    {
        public string text = string.Empty;
        public int[] numbers = new int[0];
        public float tiny;
        public AnimationCurve curve = new AnimationCurve();
        public RunTestLevel1 deep = new RunTestLevel1();
        [SerializeReference] public RunTestLink chain;
        [SerializeReference] public RunTestEffect effect;
        [SerializeReference] public RunTestEffect[] effects = new RunTestEffect[0];
        public RunTestSlot[] slots = new RunTestSlot[0];

        // What an OnValidate does to a value out of range.
        public void Limit()
        {
            for (int i = 0; i < numbers.Length; i++)
            {
                numbers[i] = Math.Min(numbers[i], 1000);
            }
        }
    }

    [Serializable]
    public class RunTestSlot
    {
        public int cost;
        [SerializeReference] public RunTestEffect effect;
    }

    [Serializable]
    public class RunTestLevel1
    {
        public RunTestLevel2 a = new RunTestLevel2();
    }

    [Serializable]
    public class RunTestLevel2
    {
        public RunTestLevel3 b = new RunTestLevel3();
    }

    [Serializable]
    public class RunTestLevel3
    {
        public RunTestLevel4 c = new RunTestLevel4();
    }

    [Serializable]
    public class RunTestLevel4
    {
        public RunTestLevel5 d = new RunTestLevel5();
    }

    [Serializable]
    public class RunTestLevel5
    {
        public int first;
        public int[] e = new int[2];
    }

    [Serializable]
    public class RunTestLink
    {
        public int x;
        [SerializeReference] public RunTestLink next;
    }
}
