using Content.Server.Worldgen.Systems;
using Robust.Shared.Prototypes;

namespace Content.Server.Worldgen.Components;

/// <summary>
///     This is used for controlling overall world loading, containing an index of all chunks in the map.
/// </summary>
[RegisterComponent]
// Triad: the describe sweep reads this index to skip cells it has already described, rather than
// calling GetOrCreateChunk on every coord in range and minting chunk entities to find out.
[Access(typeof(WorldControllerSystem), typeof(Content.Server._Triad.Worldgen.Cells.CellDescribeSystem))]
public sealed partial class WorldControllerComponent : Component
{
    /// <summary>
    ///     The prototype to use for chunks on this world map.
    /// </summary>
    [DataField("chunkProto")]
    public EntProtoId ChunkProto = "WorldChunk";

    /// <summary>
    ///     An index of chunks owned by the controller.
    /// </summary>
    [DataField("chunks")] public Dictionary<Vector2i, EntityUid> Chunks = new();
}

