using UnityEngine;
using UnityEngine.Playables;

namespace DotAsset.Tests
{
    // A timeline clip of a project's own.
    public class RunTestPlayable : PlayableAsset
    {
        public int amount = 1;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            return Playable.Create(graph);
        }
    }
}
