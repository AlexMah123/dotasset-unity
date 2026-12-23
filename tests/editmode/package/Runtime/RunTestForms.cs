using System;
using UnityEngine;

namespace DotAsset.Tests
{
    [Flags]
    public enum RunTestFlags
    {
        None = 0,
        Fire = 1,
        Water = 2,
        Air = 4,
    }

    // One field of each kind the value format has, for FrozenFormTests.
    public class RunTestForms : MonoBehaviour
    {
        public int beside;
        public int whole;
        public ulong big;
        public float number;
        public double precise;
        public bool flag;
        public string text;
        public char letter;
        public TextAnchor anchor;
        public RunTestFlags flags;
        public LayerMask mask;
        public Color tint;
        public Vector2 two;
        public Vector3 three;
        public Vector4 four;
        public Rect rect;
        public Quaternion turn;
        public Bounds bounds;
        public Vector2Int twoInt;
        public Vector3Int threeInt;
        public RectInt rectInt;
        public BoundsInt boundsInt;
        public Hash128 hash;
        public AnimationCurve curve;
        public Gradient gradient;
        public RunTestStruct data;
        public int[] list;
        public RunTestStruct[] structs;
        [SerializeReference] public RunTestEffect effect;
        public UnityEngine.Object any;
        public Material material;
        public Collider body;
        public Transform place;
        public Mesh mesh;
    }
}
