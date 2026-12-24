using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotAsset.Tests
{
    // Curves and gradients where a write finds no value of their own yet: a new asset, list element or instance.
    public class RunTestCurves : ScriptableObject
    {
        public AnimationCurve plain;
        public Gradient shade;
        public AnimationCurve looping = new AnimationCurve { preWrapMode = WrapMode.Loop, postWrapMode = WrapMode.PingPong };
        public List<RunTestCurvePair> list = new List<RunTestCurvePair>();
        [SerializeReference] public RunTestCurveHolder holder;
    }

    [Serializable]
    public struct RunTestCurvePair
    {
        public AnimationCurve curve;
        public Gradient gradient;
    }

    [Serializable]
    public class RunTestCurveHolder
    {
        public AnimationCurve curve = new AnimationCurve { preWrapMode = WrapMode.Loop, postWrapMode = WrapMode.PingPong };
    }
}
