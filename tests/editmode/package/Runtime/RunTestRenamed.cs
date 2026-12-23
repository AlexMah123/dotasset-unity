using UnityEngine;
using UnityEngine.Serialization;

namespace DotAsset.Tests
{
    // A component whose fields were renamed: pace was speed and still has the attribute, steps was marks, Max is an
    // auto-property that was the field max.
    public class RunTestRenamed : MonoBehaviour
    {
        [FormerlySerializedAs("speed")] public float pace = 1;
        public float[] steps = { 1, 2 };
        [field: SerializeField] public float Max { get; private set; } = 10;
    }
}
