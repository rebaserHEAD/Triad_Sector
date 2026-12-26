// SPDX-FileCopyrightText: 2026 Triad Sector
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._Triad.Worldgen.Cells;
using Content.Server.Worldgen;
using Content.Shared._Triad.Worldgen;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using Content.Shared._Triad.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests._Triad.Worldgen;

/// <summary>
///     Covers the describe/materialize seam: cells get decided as data before any entity
///     exists, materialization builds the rock that was described, and a rock that unloads
///     comes back from its stored record rather than being re-rolled.
/// </summary>
[TestFixture]
public sealed class RecordsTest
{
    private const string WorldgenConfig = "NFDefault";
    private const string NearLoader = "TriadRecordsTestLoaderNear";
    private const string FarLoader = "TriadRecordsTestLoaderFar";

    // WorldLoaderComponent.Radius is write-locked to WorldControllerSystem, so the two loader
    // sizes the tests need come from prototypes rather than field pokes.
    [TestPrototypes]
    private const string Prototypes = $@"
- type: entity
  id: {NearLoader}
  components:
  - type: WorldLoader
    radius: 128

- type: entity
  id: {FarLoader}
  components:
  - type: WorldLoader
    radius: 640
";

    /// <summary>
    ///     Builds a worldgen map with the live belt config applied and a stationary loader at
    ///     origin, then ticks until the describe pass has run.
    /// </summary>
    private static async Task<(EntityUid Map, EntityUid Loader)> SetupBelt(
        Content.IntegrationTests.Pair.TestPair pair, float describeRange, string loaderProto,
        bool needMaterialized)
    {
        var server = pair.Server;
        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var serManager = server.ResolveDependency<ISerializationManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();

        EntityUid mapUid = default;
        EntityUid loader = default;

        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, true);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeRange, describeRange);
            // Budgets high enough that a test map describes and materializes in a few ticks.
            cfg.SetCVar(TriadCCVars.WorldgenDescribeBudgetMs, 500f);
            cfg.SetCVar(TriadCCVars.WorldgenMaterializeBudgetMs, 500f);

            mapUid = mapSystem.CreateMap(out var mapId);
            protoManager.Index<WorldgenConfigPrototype>(WorldgenConfig).Apply(mapUid, serManager, entManager);

            loader = entManager.SpawnEntity(loaderProto, new MapCoordinates(Vector2.Zero, mapId));
        });

        // Describe and chunk-load both run at 1 Hz, and a pooled server under a loaded test run
        // does not give a fixed tick count a predictable amount of that. Wait on the outcome.
        var map = mapUid;
        await PoolManager.WaitUntil(server, () =>
        {
            var records = entManager.System<CellDescribeSystem>().Records.Values
                .Where(r => r.Map == map)
                .ToList();

            return needMaterialized
                ? records.Any(r => r is { State: RecordState.Materialized, Shaped: true })
                : records.Any(r => r is { State: RecordState.Dormant, Shaped: true });
        }, maxTicks: 900);

        await server.WaitIdleAsync();

        return (mapUid, loader);
    }

    private static List<DebrisRecord> RecordsOnMap(IEntityManager entManager, EntityUid map)
    {
        var describe = entManager.System<CellDescribeSystem>();
        return describe.Records.Values.Where(r => r.Map == map).ToList();
    }

    /// <summary>
    ///     Rolls the outline a client derives for this record. The recipe wire format means the
    ///     server keeps no geometry at all, so the assertions below re-derive it exactly the way
    ///     the client does: the prototype's blob parameters plus the record's seed, through the
    ///     shared generator. Null for records whose prototype carries no blob builder.
    /// </summary>
    private static Vector2i[] RollOutline(IPrototypeManager protoManager, DebrisRecord record)
    {
        if (!protoManager.TryIndex<EntityPrototype>(record.Proto, out var proto)
            || DebrisRecipe.TryFrom(proto) is not { } recipe)
            return null;

        var tiles = BlobShapeGen.Roll(new System.Random(record.Seed), recipe);

        if (tiles.Count == 0)
            return null;

        return TileOutline.Trace(tiles);
    }

    [Test]
    public async Task DescribesBeyondLoadRadius()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();

        // Sense far, load near: the gap between the two is the whole point of the tier.
        var (map, _) = await SetupBelt(pair, describeRange: 1024f, loaderProto: NearLoader, needMaterialized: false);

        await server.WaitAssertion(() =>
        {
            var records = RecordsOnMap(entManager, map);
            Assert.That(records, Is.Not.Empty, "describe pass produced no records for the belt map");

            var shaped = records.Where(r => r.Shaped).ToList();
            Assert.That(shaped, Is.Not.Empty, "no described debris was shaped to paint on radar");
            // Outlines are true silhouettes derived from (proto, seed), so the ceiling is the
            // tracer's sanity valve rather than a hull vertex cap. A real rock traces to somewhere
            // between 19 and 182 vertices depending on size tier; the floor still matters, since
            // fewer than three vertices is not a polygon.
            Assert.That(shaped.All(r => RollOutline(protoManager, r) is { Length: > 2 and <= TileOutline.MaxOutlineVerts }),
                "outlines must be bounded polygons, not degenerate or unbounded");
            Assert.That(shaped.All(r => r.Bound > 0f),
                "a shaped record must carry a collision bound, or the data-space segment gates never pass");

            var farDormant = records.Where(r => r.Point.Length() > 400f && r.State == RecordState.Dormant).ToList();
            Assert.That(farDormant, Is.Not.Empty,
                "everything described near the loader materialized; nothing is left data-only to draw at range");

            foreach (var record in farDormant)
            {
                Assert.That(record.Entity, Is.Null, "a dormant record must own no entity");
            }
        });

        // The map holds a live WorldLoader, so leaving it behind hands the next test on a
        // recycled pair a world that is still describing and loading chunks.
        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MaterializesExactlyWhatWasDescribed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();

        var (map, _) = await SetupBelt(pair, describeRange: 512f, loaderProto: FarLoader, needMaterialized: true);

        await server.WaitAssertion(() =>
        {
            var materialized = RecordsOnMap(entManager, map)
                .Where(r => r.State == RecordState.Materialized)
                .ToList();

            Assert.That(materialized, Is.Not.Empty, "nothing materialized inside the loader radius");

            foreach (var record in materialized)
            {
                Assert.That(record.Entity, Is.Not.Null);
                var ent = record.Entity!.Value;
                Assert.That(entManager.EntityExists(ent), Is.True);

                var meta = entManager.GetComponent<MetaDataComponent>(ent);
                Assert.That(meta.EntityPrototype?.ID, Is.EqualTo(record.Proto),
                    "materialized entity does not match the described prototype");

                var xform = entManager.GetComponent<TransformComponent>(ent);
                var worldPos = entManager.System<SharedTransformSystem>().GetWorldPosition(xform);
                Assert.That((worldPos - record.Point).Length(), Is.LessThan(0.01f),
                    "materialized entity is not at the described point");

                // The seed the shape was described from must be the seed the grid built from.
                Assert.That(entManager.TryGetComponent<PredeterminedShapeComponent>(ent, out var shape), Is.True,
                    "materialized debris did not receive its record seed");
                Assert.That(shape!.Seed, Is.EqualTo(record.Seed));
            }
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     The radar promise, stated at the strength we actually make it: the outline painted while
    ///     dormant is the silhouette of the ROCK that loads in, not of the finished grid. Describe
    ///     models the shape roll and stops there. Decoration runs afterwards at build time and lays
    ///     tiles of its own, chiefly the RoomFill markers in the NF debris tables, so a decorated
    ///     grid traces to a slightly larger outline than the one the record derives.
    ///
    ///     So this asserts equality where nothing decorated the grid and growth-only where something
    ///     did: what built may enclose more than what was painted, never less, and never somewhere
    ///     else. That still catches everything an exact comparison caught, because a seed desync,
    ///     drift between the describe and build generators, and an outline that stops tracking the
    ///     rock all MOVE the shape rather than grow it, and a moved shape fails the bounds check.
    /// </summary>
    [Test]
    public async Task DescribedHullMatchesMaterializedGrid()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();

        var (map, _) = await SetupBelt(pair, describeRange: 512f, loaderProto: FarLoader, needMaterialized: true);

        await server.WaitAssertion(() =>
        {
            var mapSystem = entManager.System<SharedMapSystem>();
            var exact = 0;
            var decorated = 0;
            var all = RecordsOnMap(entManager, map);
            var materializedCount = all.Count(r => r.State == RecordState.Materialized);
            var withShape = all.Count(r => r.State == RecordState.Materialized && r.Shaped);
            var withGrid = all.Count(r => r.State == RecordState.Materialized && r.Entity is { } e
                                          && entManager.HasComponent<MapGridComponent>(e));

            foreach (var record in all)
            {
                if (record is not { State: RecordState.Materialized, Shaped: true, Entity: { } ent }
                    || !entManager.TryGetComponent<MapGridComponent>(ent, out var grid))
                    continue;

                // What radar painted: the client-side derivation, reproduced here.
                var described = RollOutline(protoManager, record);
                Assert.That(described, Is.Not.Null,
                    $"a shaped record of {record.Proto} no longer derives an outline");

                // Take the grid's real tiles, not their bounding box. Comparing boxes only ever
                // constrained four numbers out of a couple of hundred tiles and said nothing at
                // all about shape.
                var tiles = mapSystem.GetAllTilesEnumerator(ent, grid);
                var gridTiles = new List<BlobTile>();

                while (tiles.MoveNext(out var tile))
                {
                    gridTiles.Add(new BlobTile(tile.Value.GridIndices, 0));
                }

                if (gridTiles.Count == 0)
                    continue;

                var fromGrid = TileOutline.Trace(gridTiles);

                Assert.That(fromGrid, Is.Not.Null,
                    $"could not trace the materialized grid of {record.Proto}");

                if (described!.SequenceEqual(fromGrid!))
                {
                    exact++;
                    continue;
                }

                // Decorated. The described silhouette still has to sit inside what actually built,
                // and that is what separates "a room was laid on top of the rock" from "we described
                // a different rock": decoration only ever adds tiles, so it can only push the
                // outline outward. Anything that moves the shape breaks containment immediately.
                var (describedMin, describedMax) = Bounds(described);
                var (builtMin, builtMax) = Bounds(fromGrid!);

                Assert.That(
                    builtMin.X <= describedMin.X && builtMin.Y <= describedMin.Y
                    && builtMax.X >= describedMax.X && builtMax.Y >= describedMax.Y, Is.True,
                    $"the outline painted at range is not inside the rock that loaded for {record.Proto}: "
                    + $"described {describedMin}..{describedMax} against {builtMin}..{builtMax} from the grid");

                Assert.That(OutlineMath.EnclosedCells(fromGrid!), Is.GreaterThanOrEqualTo(OutlineMath.EnclosedCells(described)),
                    $"the materialized grid of {record.Proto} encloses less than the outline painted for it");

                decorated++;
            }

            // At least one undecorated rock has to be in the sample, or the equality half of the
            // promise is never exercised and this degenerates into the containment check alone.
            Assert.That(exact, Is.GreaterThan(0),
                $"no undecorated blob debris was available to compare exactly against its outline "
                + $"(records={all.Count} materialized={materializedCount} withShape={withShape} "
                + $"withGrid={withGrid} exact={exact} decorated={decorated})");
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     The dormancy round-trip, which is the records system's actual distinguishing behaviour and
    ///     the one thing the fixture summary claimed that nothing asserted.
    ///
    ///     Stock worldgen is per-load-generation: unload a chunk, let the GC take the debris, come
    ///     back, and the placer draws a fresh Poisson sample, so the belt you return to is a
    ///     different belt. The records are persistent: the record outlives its entity, so the
    ///     same rock comes back at the same point with the same seed and the same silhouette.
    ///
    ///     This drives the seam directly rather than flying a loader out of range and waiting on the
    ///     worldgen GC queue. That queue only drains past a minimum depth, so going through it would
    ///     make this slow and would hang the fork's central guarantee off unrelated GC tuning. What
    ///     is simulated is exactly what the world controller does: drop LoadedChunkComponent, let
    ///     the debris be deleted, then raise the same WorldChunkLoadedEvent on the way back in. The
    ///     handlers under test (OnDebrisTerminating, OnCellLoaded, EnqueueCell) are the real ones.
    /// </summary>
    [Test]
    public async Task UnloadedRockComesBackAsTheSameRock()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();

        var (map, _) = await SetupBelt(pair, describeRange: 512f, loaderProto: FarLoader, needMaterialized: true);

        var mapSystem = entManager.System<SharedMapSystem>();

        // Identity of one materialized rock, plus the shape it actually built, captured before the
        // unload so the comparison after it is against evidence rather than against the record.
        var recordId = 0;
        var seed = 0;
        var proto = string.Empty;
        var point = Vector2.Zero;
        EntityUid cell = default;
        var outlineBefore = System.Array.Empty<Vector2i>();

        await server.WaitAssertion(() =>
        {
            var subject = RecordsOnMap(entManager, map).FirstOrDefault(r =>
                r is { State: RecordState.Materialized, Shaped: true, Entity: not null }
                && entManager.HasComponent<MapGridComponent>(r.Entity!.Value));

            Assert.That(subject, Is.Not.Null, "no materialized blob debris to round-trip");

            recordId = subject!.Id;
            seed = subject.Seed;
            proto = subject.Proto;
            point = subject.Point;
            cell = subject.Cell;
            outlineBefore = TraceGrid(entManager, mapSystem, subject.Entity!.Value);

            Assert.That(outlineBefore, Is.Not.Empty, "could not trace the rock before unloading it");
        });

        // Unload the cell, then let the debris go the way the GC would take it.
        await server.WaitPost(() =>
        {
            entManager.RemoveComponent<LoadedChunkComponent>(cell);

            var record = entManager.System<CellDescribeSystem>().Records[recordId];
            entManager.DeleteEntity(record.Entity!.Value);
        });

        await server.WaitRunTicks(5);
        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var describe = entManager.System<CellDescribeSystem>();

            // The record surviving its entity is the whole mechanism. If the terminating handler
            // took the destroyed-in-play branch instead, it would be gone from here and the rock
            // would never come back.
            Assert.That(describe.Records.ContainsKey(recordId), Is.True,
                "the record was deleted when its cell unloaded; an unloaded rock is being treated as a destroyed one");

            var record = describe.Records[recordId];

            Assert.Multiple(() =>
            {
                Assert.That(record.State, Is.EqualTo(RecordState.Dormant), "unloaded record did not return to dormant");
                Assert.That(record.Entity, Is.Null, "dormant record still points at a dead entity");
                Assert.That(record.Seed, Is.EqualTo(seed), "the seed moved, so the rock would rebuild as a different shape");
                Assert.That(record.Point, Is.EqualTo(point), "the rock moved while it was away");
                Assert.That(record.Proto, Is.EqualTo(proto), "the rock changed prototype while it was away");
            });
        });

        // Back into loader range: same event the world controller raises.
        await server.WaitPost(() =>
        {
            entManager.EnsureComponent<LoadedChunkComponent>(cell);

            var coords = entManager.GetComponent<WorldChunkComponent>(cell).Coordinates;
            var ev = new WorldChunkLoadedEvent(cell, coords);
            entManager.EventBus.RaiseLocalEvent(cell, ref ev);
        });

        await PoolManager.WaitUntil(server, () =>
        {
            var records = entManager.System<CellDescribeSystem>().Records;
            return records.TryGetValue(recordId, out var r) && r.State == RecordState.Materialized;
        }, maxTicks: 900);

        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var record = entManager.System<CellDescribeSystem>().Records[recordId];
            var outlineAfter = TraceGrid(entManager, mapSystem, record.Entity!.Value);

            Assert.That(outlineAfter, Is.Not.Empty, "could not trace the rock after it came back");
            Assert.That(outlineAfter, Is.EqualTo(outlineBefore),
                $"the rock that came back is not the rock that left for {proto}: "
                + $"{outlineBefore.Length} verts before against {outlineAfter.Length} after");
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     A cell whose load-time describe the budget refused still materializes once the sweep
    ///     describes it. The cell is already loaded by then, so no load event follows its records,
    ///     and the describe itself is the only thing left to enqueue them. If that link breaks, radar
    ///     paints those rocks and data space stops shots on them with no grid behind them, and a
    ///     ship flies straight through.
    ///
    ///     The burst is staged the way the world controller loads, the loader's whole footprint in
    ///     one tick, with the describe pool at zero so the refusals do not hang on runner speed. The
    ///     sweep then works at the shipping describe budget. The materialize budget stays generous:
    ///     its pacing is not under test, and the shipping rate would only lengthen the wait.
    /// </summary>
    [Test]
    public async Task CellDescribedAfterItLoadedStillMaterializes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var serManager = server.ResolveDependency<ISerializationManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();
        var controller = entManager.System<WorldControllerSystem>();

        EntityUid mapUid = default;
        var refused = new HashSet<EntityUid>();
        var burstSize = 0;

        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, true);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeRange, 1024f);
            cfg.SetCVar(TriadCCVars.WorldgenMaterializeBudgetMs, 500f);

            // The pool is checked before a describe rather than after, so a zero budget lets the
            // tick's first describe through and refuses every one after it.
            cfg.SetCVar(TriadCCVars.WorldgenDescribeBudgetMs, 0f);

            mapUid = mapSystem.CreateMap(out var mapId);
            protoManager.Index<WorldgenConfigPrototype>(WorldgenConfig).Apply(mapUid, serManager, entManager);

            // Keeps the burst wanted once the controller's own pass runs, and is the source the
            // sweep describes around.
            var loader = entManager.SpawnEntity(FarLoader, new MapCoordinates(Vector2.Zero, mapId));
            var loaderRadius = entManager.GetComponent<WorldLoaderComponent>(loader).Radius;

            // The controller's load pass for this loader (WorldControllerSystem.TryAddChunkLoader):
            // the same footprint, every chunk loaded in one tick.
            var radius = (int) MathF.Ceiling(loaderRadius / (float) WorldGen.ChunkSize) + 1;
            var chunks = new GridPointsNearEnumerator(Vector2i.Zero, radius);
            while (chunks.MoveNext(out var coords))
            {
                if (controller.GetOrCreateChunk(coords.Value, mapUid) is not { } cell)
                    continue;

                entManager.EnsureComponent<LoadedChunkComponent>(cell);
                burstSize++;

                if (!entManager.HasComponent<CellRecordsComponent>(cell))
                    refused.Add(cell);
            }

            cfg.SetCVar(TriadCCVars.WorldgenDescribeBudgetMs, TriadCCVars.WorldgenDescribeBudgetMs.DefaultValue);
        });

        Assert.That(refused, Is.Not.Empty,
            $"all {burstSize} chunks of the burst described at load, so nothing reached the late-describe path");

        // Wait on the outcome rather than a tick count: the sweep runs at 1 Hz, its drain is capped
        // per tick, and a pooled server under a loaded run gives a fixed count no predictable
        // amount of either.
        var map = mapUid;
        var settled = false;
        for (var ticks = 0; ticks < 1800 && !settled; ticks += 10)
        {
            await server.WaitRunTicks(10);
            await server.WaitPost(() =>
                settled = StrandedInLoadedCells(entManager, map, out var undescribed).Count == 0 && undescribed == 0);
        }

        await server.WaitAssertion(() =>
        {
            var stranded = StrandedInLoadedCells(entManager, map, out var undescribed);
            var neverQueued = stranded.Count(r => !r.Queued);
            var inRefused = RecordsOnMap(entManager, map).Count(r => refused.Contains(r.Cell));

            Assert.Multiple(() =>
            {
                Assert.That(inRefused, Is.GreaterThan(0),
                    $"the {refused.Count} refused cells rolled no debris, so there was nothing to strand");
                Assert.That(undescribed, Is.Zero, $"{undescribed} loaded cells were never described");
                Assert.That(stranded, Is.Empty,
                    $"{stranded.Count} rocks in loaded cells are still dormant ({neverQueued} never queued): "
                    + "radar paints them and data space stops shots on them, but no grid exists, so a ship flies through");
            });
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     Deleting a map while its sweep still has cells pending is silent. The pending list lives
    ///     until the next 1 Hz collect, so the drain meets the dead map's coords on the ticks
    ///     between. The shipping describe budget and range keep the list long: roughly 1900 cells
    ///     at 3072 m, drained a budget slice a tick. The pair's return fails on any error logged in
    ///     those ticks.
    /// </summary>
    [Test]
    public async Task DeletedMapWithPendingCellsDrainsSilently()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var serManager = server.ResolveDependency<ISerializationManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();

        EntityUid mapUid = default;

        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, true);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeRange, 3072f);
            cfg.SetCVar(TriadCCVars.WorldgenDescribeBudgetMs, TriadCCVars.WorldgenDescribeBudgetMs.DefaultValue);

            mapUid = mapSystem.CreateMap(out var mapId);
            protoManager.Index<WorldgenConfigPrototype>(WorldgenConfig).Apply(mapUid, serManager, entManager);
            entManager.SpawnEntity(FarLoader, new MapCoordinates(Vector2.Zero, mapId));
        });

        // Chunk loads describe the loader's own cells, so only the sweep's drain writes records into
        // a cell outside it. One there proves the list is live, and nearest-first, the ring out to
        // 3072 m is still pending when the map goes.
        var map = mapUid;
        await PoolManager.WaitUntil(server, () => RecordsOnMap(entManager, map)
            .Any(r => !entManager.HasComponent<LoadedChunkComponent>(r.Cell)), maxTicks: 900);

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await server.WaitRunTicks(5);

        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     Every dormant, non-ghost record in a loaded cell on the map: rocks the radar paints whose
    ///     grid has not been built. <paramref name="undescribed"/> counts loaded cells on the map that
    ///     carry no records at all.
    /// </summary>
    private static List<DebrisRecord> StrandedInLoadedCells(IEntityManager entManager, EntityUid map,
        out int undescribed)
    {
        undescribed = 0;
        var stranded = new List<DebrisRecord>();
        var query = entManager.EntityQueryEnumerator<LoadedChunkComponent, WorldChunkComponent>();

        while (query.MoveNext(out var uid, out _, out var chunk))
        {
            if (chunk.Map != map)
                continue;

            if (!entManager.TryGetComponent<CellRecordsComponent>(uid, out var records))
            {
                undescribed++;
                continue;
            }

            stranded.AddRange(records.Records.Values.Where(r => r is { State: RecordState.Dormant, GaveUp: false }));
        }

        return stranded;
    }

    /// <summary>
    ///     The kill switch has to be a rollback, not a pause. Records that outlive the switch are
    ///     records that re-materialize the moment it comes back on, alongside whatever the stock
    ///     burst-spawn placer built in the meantime: not on top of it, since the spawn-site
    ///     collision check holds, but roughly double the population in every cell visited while the
    ///     tier was off, charged to PVS and broadphase for the rest of the round with nothing to
    ///     clear it.
    ///
    ///     Asserts the retirement directly rather than staging a full off/on/reload cycle. The
    ///     fuller regression is possible but it depends on unload timing and on the worldgen GC
    ///     queue's minimum drain depth, which makes it flaky for no extra signal: if the records are
    ///     gone, there is nothing left to double with.
    /// </summary>
    [Test]
    public async Task DisablingRetiresDescribedCells()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();

        var (map, _) = await SetupBelt(pair, describeRange: 512f, loaderProto: FarLoader, needMaterialized: false);

        await server.WaitAssertion(() =>
        {
            Assert.That(RecordsOnMap(entManager, map), Is.Not.Empty,
                "nothing was described, so flipping the switch would prove nothing");
        });

        await server.WaitPost(() => cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, false));
        await server.WaitRunTicks(5);
        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var stillDormant = 0;
            var query = entManager.EntityQueryEnumerator<CellRecordsComponent>();
            while (query.MoveNext(out _, out _))
                stillDormant++;

            Assert.Multiple(() =>
            {
                // Scoped to this map rather than the whole dictionary: it is process-wide and shared
                // with any other fixture running against the same pooled server.
                Assert.That(RecordsOnMap(entManager, map), Is.Empty,
                    "records survived the kill switch; switching back on would build this roll on top of "
                    + "whatever the stock placer spawned while it was off");
                Assert.That(stillDormant, Is.Zero,
                    "cells are still marked described after the tier was switched off, so they would never be re-rolled");
            });
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     The traced silhouette of a live debris grid's own tiles. Empty rather than null when the
    ///     entity is not a grid, has no tiles, or cannot be traced: this project is not in a nullable
    ///     annotation context, and the callers only ever need "did we get a shape".
    /// </summary>
    private static Vector2i[] TraceGrid(IEntityManager entManager, SharedMapSystem mapSystem, EntityUid ent)
    {
        if (!entManager.TryGetComponent<MapGridComponent>(ent, out var grid))
            return System.Array.Empty<Vector2i>();

        var tiles = mapSystem.GetAllTilesEnumerator(ent, grid);
        var gridTiles = new List<BlobTile>();

        while (tiles.MoveNext(out var tile))
        {
            gridTiles.Add(new BlobTile(tile.Value.GridIndices, 0));
        }

        if (gridTiles.Count == 0)
            return System.Array.Empty<Vector2i>();

        return TileOutline.Trace(gridTiles) ?? System.Array.Empty<Vector2i>();
    }

    /// <summary>Inclusive integer bounding corners of an outline.</summary>
    private static (Vector2i Min, Vector2i Max) Bounds(Vector2i[] outline)
    {
        var min = outline[0];
        var max = outline[0];

        foreach (var vert in outline)
        {
            min = new Vector2i(System.Math.Min(min.X, vert.X), System.Math.Min(min.Y, vert.Y));
            max = new Vector2i(System.Math.Max(max.X, vert.X), System.Math.Max(max.Y, vert.Y));
        }

        return (min, max);
    }

    /// <summary>
    ///     Deleting a materialized rock while its cell is still loaded is destruction, not a
    ///     garbage collection: the record goes away so the contact does not linger.
    /// </summary>
    [Test]
    public async Task DestroyingLoadedDebrisRemovesItsRecord()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();
        var entManager = server.ResolveDependency<IEntityManager>();

        var (map, _) = await SetupBelt(pair, describeRange: 512f, loaderProto: FarLoader, needMaterialized: true);

        var recordId = 0;
        await server.WaitPost(() =>
        {
            var record = RecordsOnMap(entManager, map)
                .First(r => r.State == RecordState.Materialized && r.Entity is not null);

            recordId = record.Id;
            entManager.DeleteEntity(record.Entity!.Value);
        });

        await pair.Server.WaitRunTicks(10);
        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var describe = entManager.System<CellDescribeSystem>();
            Assert.That(describe.Records.ContainsKey(recordId), Is.False,
                "a rock destroyed in play left its record behind, so radar would keep painting it");
        });

        await server.WaitPost(() => entManager.DeleteEntity(map));
        await pair.CleanReturnAsync();
    }

    /// <summary>
    ///     With the tier switched off, nothing describes and the stock burst-spawn path is
    ///     the only thing building debris. This is the revert switch working.
    /// </summary>
    [Test]
    public async Task DisabledFallsBackToStockPlacer()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitIdleAsync();

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var serManager = server.ResolveDependency<ISerializationManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();

        EntityUid mapUid = default;
        await server.WaitPost(() =>
        {
            cfg.SetCVar(TriadCCVars.WorldgenRecordsEnabled, false);

            mapUid = mapSystem.CreateMap(out var mapId);
            protoManager.Index<WorldgenConfigPrototype>(WorldgenConfig).Apply(mapUid, serManager, entManager);

            entManager.SpawnEntity(FarLoader, new MapCoordinates(Vector2.Zero, mapId));
        });

        var map = mapUid;
        await PoolManager.WaitUntil(server, () =>
        {
            var debris = entManager.EntityQueryEnumerator<OwnedDebrisComponent, TransformComponent>();
            while (debris.MoveNext(out _, out _, out var xform))
            {
                if (xform.MapUid == map)
                    return true;
            }

            return false;
        }, maxTicks: 900);

        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            Assert.That(RecordsOnMap(entManager, mapUid), Is.Empty,
                "the describe service ran with records disabled");

            // Scoped to this map: a pooled server carries cells from whichever test ran before.
            var cells = entManager.EntityQueryEnumerator<CellRecordsComponent, TransformComponent>();
            while (cells.MoveNext(out _, out _, out var xform))
            {
                Assert.That(xform.MapUid, Is.Not.EqualTo(mapUid), "cells were described with the tier disabled");
            }

            // The stock placer is the only thing spawning now, and it still spawns.
            var debris = entManager.EntityQueryEnumerator<OwnedDebrisComponent, TransformComponent>();
            var stockSpawned = false;
            while (!stockSpawned && debris.MoveNext(out _, out _, out var xform))
            {
                stockSpawned = xform.MapUid == mapUid;
            }

            Assert.That(stockSpawned, Is.True, "the stock placer spawned nothing with records disabled");
        });

        await server.WaitPost(() => entManager.DeleteEntity(mapUid));
        await pair.CleanReturnAsync();
    }
}
