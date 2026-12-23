using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace DotAsset.Tests
{
    [Serializable]
    public class RunTestFloatEvent : UnityEvent<float>
    {
    }

    [Serializable]
    public class RunTestEventEntry
    {
        public int id;
        public UnityEvent<float> callback = new UnityEvent<float>();
    }

    // Events and the methods they call, for rule R7 of AuditMissingReference.
    public class RunTestEvents : MonoBehaviour
    {
        public UnityEvent plain = new UnityEvent();
        public RunTestFloatEvent moved = new RunTestFloatEvent();
        public List<RunTestEventEntry> entries = new List<RunTestEventEntry>();

        public float Volume { get; set; }

        public void Fire()
        {
        }

        public void Take(float value)
        {
        }

        public void Name(string value)
        {
        }
    }
}
