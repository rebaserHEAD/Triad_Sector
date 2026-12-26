// SPDX-FileCopyrightText: 2026 Triad Sector
//
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Server._Triad.Worldgen.Cells;

/// <summary>
///     Marks a world chunk entity as described by the describe service and holds its
///     debris records. Presence of this component means the cell's contents are decided;
///     an empty record set is a described-and-empty cell, not an undescribed one.
/// </summary>
[RegisterComponent]
[Access(typeof(CellDescribeSystem), typeof(DebrisMaterializeQueueSystem), typeof(DebrisCaptureSystem))]
public sealed partial class CellRecordsComponent : Component
{
    /// <summary>
    ///     Keyed by <see cref="DebrisRecord.Id"/>, never by position: a record's
    ///     <see cref="DebrisRecord.Point"/> moves when its rock is pushed.
    /// </summary>
    public readonly Dictionary<int, DebrisRecord> Records = new();
}
