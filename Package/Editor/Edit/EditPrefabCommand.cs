using System.Collections.Generic;

namespace DotAsset
{
    // Edits prefabs in an isolated preview scene: add, delete, rename, move GameObjects, add and remove components,
    // set properties and references, add nested prefab instances, revert or unpack instances.
    // The prefab is saved only when every op of the target succeeded. Op reference: HierarchyEditor, Documentation~/Edit.md.
    // Usage: dotasset.py EditPrefab --args '-spec="C:/temp/prefab.json" -apply'
    // Documentation~/Edit.md
    public sealed class EditPrefabCommand : DotAssetCommand
    {
        public override string Summary
        {
            get { return "Prefab GameObjects, components, properties and nested instances, all or nothing per prefab"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            return HierarchyEditor.RunSpec<PrefabSession>(ctx, "prefab", PrefabSession.Open,
                session => new HierarchyEditor(session.Root, session.Path, ctx.Log));
        }
    }
}
