// SPDX-FileCopyrightText: 2026 Triad Sector
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._Triad.Worldgen.Cells;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Prototypes;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.Worldgen;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests._Triad.Worldgen;

/// <summary>
///     Debris is pushable, and a rock's pose is record state: it comes back where it was left,
///     turned the way it was left, and at rest, whichever rung rebuilds it. Data space reads the
///     same pose, so a turned rock blocks shots where its tiles actually are.
/// </summary>
[TestFixture]
public sealed class RecordPoseTest
{
    private const string LoaderProto = "TriadPoseTestLoader";
    private const string RockProto = "TriadPoseTestRock";
    private const int RotatedRecordId = 920_101;
    private const float ShoveLength = 2f;

    [TestPrototypes]
    private const string Prototypes = $@"
- type: entity
  id: {LoaderProto}
  components:
  - type: WorldLoader
    radius: 640

- type: entity
  id: {RockProto}
  components:
  - type: BlobFloorPlanBuilder
    radius: 6
    floorPlacements: 14
    blobDrawProb: 0.5
    floorTileset:
    - FloorAsteroidSand
";

    private static async Task<(EntityUid Map, MapId MapId, EntityUid Loader)> SetupBelt(
        Content.IntegrationTests.Pair.TestPair pair)
    {
        var server = pair.Server;
        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var serManager = server.ResolveDependency<ISerializationManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();
        var describe = server.System<CellDescribeSystem>();

        EntityUid mapUid = default;
        MapId mapId = default;
        EntityUid loader = default;

        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, true);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeRange, 512f);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeBudgetMs, 500f);
            cfg.SetCVar(TriadCCVars.WorldgenMaterializeBudgetMs, 500f);
            cfg.SetCVar(TriadCCVars.WorldgenUnloadGraceS, 0f);

            mapUid = mapSystem.CreateMap(out mapId);
            protoManager.Index<WorldgenConfigPrototype>("NFDefault").Apply(mapUid, serManager, entManager);
            loader = entManager.SpawnEntity(LoaderProto, new MapCoordinates(Vector2.Zero, mapId));
        });

        var map = mapUid;
        await PoolManager.WaitUntil(server, () => describe.Records.Values.Any(r => IsPristineGrid(entManager, r, map)),
            maxTicks: 900);
        await server.WaitIdleAsync();

        return (mapUid, mapId, loader);
    }

    private static bool IsPristineGrid(IEntityManager entManager, DebrisRecord r, EntityUid map)
    {
        return r.Map == map
               && r is { State: RecordState.Materialized, Shaped: true, Captured: false, Entity: { } ent }
               && entManager.HasComponent<MapGridComponent>(ent);
    }

    /// <summary>
    ///     A pristine rock and a shove of <see cref="ShoveLength"/> away from its nearest
    ///     neighbouring grid, chosen so the destination's safety box (the materialize queue's
    ///     spawn gate, <c>DebrisMaterializeQueueSystem</c>'s <c>HasCollisions</c> call) holds no
    ///     other grid even grown by <paramref name="margin"/>. Without that, a neighbour inside the
    ///     box refuses the rebuild and the test reads a gate refusal as a pose bug.
    /// </summary>
    private static (DebrisRecord Record, Vector2 Shove) PickShove(IEntityManager entManager, EntityUid map,
        MapId mapId, float margin)
    {
        var describe = entManager.System<CellDescribeSystem>();
        var mapSystem = entManager.System<SharedMapSystem>();
        var xformSys = entManager.System<SharedTransformSystem>();
        var grids = new List<Entity<MapGridComponent>>();

        foreach (var record in describe.Records.Values.Where(r => IsPristineGrid(entManager, r, map)))
        {
            var self = record.Entity!.Value;
            var placer = entManager.GetComponent<DebrisFeaturePlacerControllerComponent>(record.Cell);
            var origin = xformSys.GetWorldPosition(self);
            var reach = placer.SafetyZoneRadius + margin + ShoveLength;

            grids.Clear();
            mapSystem.FindGridsIntersecting(mapId, Box2.UnitCentered.Enlarged(reach * 2f).Translated(origin), ref grids);

            var away = Vector2.UnitX;
            var nearest = float.MaxValue;
            foreach (var other in grids)
            {
                if (other.Owner == self)
                    continue;

                var offset = origin - xformSys.GetWorldPosition(other.Owner);
                if (offset.LengthSquared() < nearest && offset.LengthSquared() > 0f)
                {
                    nearest = offset.LengthSquared();
                    away = Vector2.Normalize(offset);
                }
            }

            var shove = away * ShoveLength;
            var gate = Box2.UnitCentered.Enlarged(placer.SafetyZoneRadius + margin).Translated(origin + shove);

            grids.Clear();
            mapSystem.FindGridsIntersecting(mapId, gate, ref grids);
            if (grids.All(g => g.Owner == self))
                return (record, shove);
        }

        Assert.Fail("no pristine rock on the belt can be shoved clear of its neighbours' safety boxes");
        return default;
    }

    private static HashSet<Vector2i> LocalTiles(IEntityManager entManager, SharedMapSystem mapSystem, EntityUid grid)
    {
        var gridComp = entManager.GetComponent<MapGridComponent>(grid);
        return mapSystem.GetAllTiles(grid, gridComp).Select(t => t.GridIndices).ToHashSet();
    }

    private static int OwnedDebrisEntries(IEntityManager entManager, EntityUid debris)
    {
        var count = 0;
        var query = entManager.EntityQueryEnumerator<DebrisFeaturePlacerControllerComponent>();
        while (query.MoveNext(out _, out var placer))
        {
            count += placer.OwnedDebris.Values.Count(v => v == debris);
        }

        return count;
    }

    /// <summary>
    ///     An untouched rock pushed and turned before its cell unloads stays on the free rung (no
    ///     blob) yet rebuilds at the pose it was left in, at rest, as the same rock. Unload and
    ///     teardown share one tick, so no physics step moves the grid between the pose read and the
    ///     snapshot under test, and the neighbours stay loaded, so the gate sees what the pick saw.
    /// </summary>
    [Test]
    public async Task PushedRockComesBackWhereItWasLeftAtRest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();
        var describe = server.System<CellDescribeSystem>();
        var capture = server.System<DebrisCaptureSystem>();
        var xformSys = entManager.System<SharedTransformSystem>();
        var physics = entManager.System<SharedPhysicsSystem>();
        var mapSystem = entManager.System<SharedMapSystem>();

        var (map, mapId, _) = await SetupBelt(pair);

        DebrisRecord record = null!;
        HashSet<Vector2i> tilesBefore = null!;
        var leftAt = Vector2.Zero;
        var leftRot = Angle.Zero;
        var versionBefore = 0;

        await server.WaitPost(() =>
        {
            (record, var shove) = PickShove(entManager, map, mapId, margin: 0.5f);
            var grid = record.Entity!.Value;
            tilesBefore = LocalTiles(entManager, mapSystem, grid);
            versionBefore = record.Version;

            // Two shoves, the second from where the first left it: the placer's per-move
            // bookkeeping only goes wrong from the second move on.
            var start = record.Point;
            xformSys.SetWorldPositionRotation(grid, start + shove * 0.5f, new Angle(0.4));
            xformSys.SetWorldPositionRotation(grid, start + shove, new Angle(1.1));
            physics.SetLinearVelocity(grid, new Vector2(5f, 0f));
            physics.SetAngularVelocity(grid, 0.3f);

            Assert.Multiple(() =>
            {
                Assert.That(OwnedDebrisEntries(entManager, grid), Is.EqualTo(1),
                    "the placer holds the moved rock under more than one key; every move leaks an entry");
                Assert.That(entManager.GetComponent<RecordedDebrisComponent>(grid).Touched, Is.False,
                    "moving a rock marked it touched; every pushed rock would pay for a blob");
            });

            (leftAt, leftRot) = xformSys.GetWorldPositionRotation(grid);

            entManager.RemoveComponent<LoadedChunkComponent>(record.Cell);
            entManager.DeleteEntity(grid);
        });

        await server.WaitAssertion(() =>
        {
            Assert.That(describe.Records.ContainsKey(record.Id), Is.True,
                "the record was deleted at teardown; an unloaded rock was treated as a destroyed one");

            Assert.Multiple(() =>
            {
                Assert.That(record.State, Is.EqualTo(RecordState.Dormant));
                Assert.That(record.Point, Is.EqualTo(leftAt),
                    "the record kept its old position; the rock would snap back to where it spawned");
                Assert.That(record.Rotation, Is.EqualTo(leftRot), "the record kept its old rotation");
                Assert.That(record.Version, Is.EqualTo(versionBefore + 1),
                    "the pose changed without a version bump, so radar would not re-send the contact");
                Assert.That(record.Captured, Is.False, "a pushed but untouched rock was captured");
                Assert.That(capture.HasBlob(record.Id), Is.False, "a pushed but untouched rock paid for a blob");
            });
        });

        // The loader never moved, so the world controller reloads the cell on its next pass and
        // the queue rebuilds the rock from the pristine rung.
        await PoolManager.WaitUntil(server, () => record is { State: RecordState.Materialized, Entity: not null },
            maxTicks: 900);

        await server.WaitAssertion(() =>
        {
            var grid = record.Entity!.Value;
            var (pos, rot) = xformSys.GetWorldPositionRotation(grid);
            var body = entManager.GetComponent<PhysicsComponent>(grid);

            Assert.Multiple(() =>
            {
                Assert.That((pos - leftAt).Length(), Is.LessThan(1e-3f), $"rebuilt at {pos}, left at {leftAt}");
                Assert.That(rot.EqualsApprox(leftRot, 1e-5), Is.True, $"rebuilt turned {rot}, left turned {leftRot}");
                Assert.That(body.LinearVelocity, Is.EqualTo(Vector2.Zero), "the rebuilt rock is moving");
                Assert.That(body.AngularVelocity, Is.EqualTo(0f), "the rebuilt rock is spinning");
                Assert.That(LocalTiles(entManager, mapSystem, grid), Is.EquivalentTo(tilesBefore),
                    "the rebuilt rock is not the rock that left");
            });
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     A touched rock left drifting and spinning captures, and its blob restores at the record's
    ///     pose with no motion: the blob carries content, never momentum. The GC may tear the grid
    ///     down on its own schedule, so the pose is read off the record rather than predicted. The
    ///     drift is kept slow so the rock stays inside the margin the pick cleared.
    /// </summary>
    [Test]
    public async Task CapturedRockRestoresAtItsRecordPoseAtRest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();
        var tileMan = server.ResolveDependency<ITileDefinitionManager>();
        var describe = server.System<CellDescribeSystem>();
        var capture = server.System<DebrisCaptureSystem>();
        var xformSys = entManager.System<SharedTransformSystem>();
        var physics = entManager.System<SharedPhysicsSystem>();
        var mapSystem = entManager.System<SharedMapSystem>();

        var (map, mapId, loader) = await SetupBelt(pair);

        DebrisRecord record = null!;
        var spawnPoint = Vector2.Zero;
        Vector2i minedTile = default;
        int steelTileId = default;

        await server.WaitPost(() =>
        {
            (record, var shove) = PickShove(entManager, map, mapId, margin: 3f);
            spawnPoint = record.Point;

            var grid = record.Entity!.Value;
            var gridComp = entManager.GetComponent<MapGridComponent>(grid);
            minedTile = mapSystem.GetAllTiles(grid, gridComp).First().GridIndices;
            steelTileId = tileMan["FloorSteel"].TileId;
            mapSystem.SetTile(grid, gridComp, minedTile, new Tile(steelTileId));

            xformSys.SetWorldPositionRotation(grid, spawnPoint + shove, new Angle(-0.8));
            physics.SetLinearVelocity(grid, Vector2.Normalize(shove) * 0.5f);
            physics.SetAngularVelocity(grid, 0.2f);

            entManager.DeleteEntity(loader);
        });

        await PoolManager.WaitUntil(server, () => capture.HasBlob(record.Id), maxTicks: 300);

        await server.WaitPost(() =>
        {
            if (record.Entity is { } ent && entManager.EntityExists(ent))
                entManager.DeleteEntity(ent);
        });
        await PoolManager.WaitUntil(server, () => record.State == RecordState.Dormant, maxTicks: 60);

        var leftAt = Vector2.Zero;
        var leftRot = Angle.Zero;

        await server.WaitAssertion(() =>
        {
            leftAt = record.Point;
            leftRot = record.Rotation;

            Assert.Multiple(() =>
            {
                Assert.That(record.Captured, Is.True, "the touched rock did not capture");
                Assert.That((leftAt - spawnPoint).Length(), Is.GreaterThan(1f),
                    "the captured record kept its spawn point; the rock would come back where it spawned");
                Assert.That(leftRot.Theta, Is.Not.EqualTo(0d), "the captured record kept no rotation");
            });
        });

        await server.WaitPost(() => entManager.SpawnEntity(LoaderProto, new MapCoordinates(leftAt, mapId)));
        await PoolManager.WaitUntil(server, () => record is { State: RecordState.Materialized, Entity: not null },
            maxTicks: 900);

        await server.WaitAssertion(() =>
        {
            var grid = record.Entity!.Value;
            var gridComp = entManager.GetComponent<MapGridComponent>(grid);
            var (pos, rot) = xformSys.GetWorldPositionRotation(grid);
            var body = entManager.GetComponent<PhysicsComponent>(grid);

            Assert.Multiple(() =>
            {
                Assert.That(mapSystem.GetTileRef(grid, gridComp, minedTile).Tile.TypeId, Is.EqualTo(steelTileId),
                    "the rock came back from its seed, not its blob; the rest of this test proves nothing");
                Assert.That((pos - leftAt).Length(), Is.LessThan(1e-3f), $"restored at {pos}, record says {leftAt}");
                Assert.That(rot.EqualsApprox(leftRot, 1e-5), Is.True, $"restored turned {rot}, record says {leftRot}");
                Assert.That(body.LinearVelocity, Is.EqualTo(Vector2.Zero), "the blob carried momentum through the unload");
                Assert.That(body.AngularVelocity, Is.EqualTo(0f), "the blob carried spin through the unload");
            });
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     A turned dormant rock blocks where its tiles are in the world. The probes are placed
    ///     through the engine's own grid transform (<see cref="Matrix3Helpers.CreateTransform(in Vector2, in Angle)"/>),
    ///     so this pins data space to the frame a materialized grid would occupy: a probe at the
    ///     centre of every rolled tile hits, a probe at the centre of every empty neighbour misses.
    ///     The same probes against the unturned record must miss somewhere, or the check is vacuous.
    /// </summary>
    [Test]
    public async Task RotatedRockBlocksInItsOwnFrame()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var describe = server.System<CellDescribeSystem>();

        var map = await pair.CreateTestMap();

        var point = new Vector2(40f, 10f);
        var rotation = new Angle(0.9);
        DebrisRecord record = null!;

        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, true);

            record = new DebrisRecord
            {
                Id = RotatedRecordId,
                Map = map.MapUid,
                Point = point,
                Rotation = rotation,
                Proto = RockProto,
                Seed = 999,
                Shaped = true,
                Bound = 12f,
                State = RecordState.Dormant,
            };
            describe.Records[record.Id] = record;
        });

        await server.WaitAssertion(() =>
        {
            var recipe = DebrisRecipe.TryFrom(protoManager.Index<EntityPrototype>(RockProto))!.Value;
            var tiles = BlobShapeGen.Roll(new System.Random(record.Seed), recipe).Select(t => t.Pos).ToHashSet();
            var empty = tiles
                .SelectMany(t => new[] { t + Vector2i.Up, t + Vector2i.Down, t + Vector2i.Left, t + Vector2i.Right })
                .Where(n => !tiles.Contains(n))
                .ToHashSet();

            var world = Matrix3Helpers.CreateTransform(point, rotation);

            bool Probe(Vector2i cell)
            {
                var start = Vector2.Transform(new Vector2(cell.X + 0.5f, cell.Y + 0.5f), world);
                return describe.TryQuerySegment(map.MapUid, start, start + new Vector2(0.01f, 0f), out var hit, out _)
                       && hit == record;
            }

            var tileMisses = tiles.Where(t => !Probe(t)).ToList();
            var emptyHits = empty.Where(Probe).ToList();

            record.Rotation = Angle.Zero;
            var unturnedMisses = tiles.Count(t => !Probe(t));

            Assert.Multiple(() =>
            {
                Assert.That(tileMisses, Is.Empty, "a probe inside a rolled tile passed through the turned rock");
                Assert.That(emptyHits, Is.Empty, "a probe beside the turned rock was stopped by a tile that is not there");
                Assert.That(unturnedMisses, Is.GreaterThan(0),
                    "the unturned record blocked every turned probe; the rotation check proves nothing");
            });
        });

        await server.WaitPost(() =>
        {
            describe.Records.Remove(RotatedRecordId);
            server.EntMan.DeleteEntity(map.MapUid);
        });
        await pair.CleanReturnAsync();
    }
}
