using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class PipeSegmentInput
    {
        public long Id { get; }
        public Vec3Mm StartMm { get; }
        public Vec3Mm EndMm { get; }
        public IReadOnlyList<long> ConnectedAtStartIds { get; }
        public IReadOnlyList<long> ConnectedAtEndIds { get; }

        public PipeSegmentInput(
            long id,
            Vec3Mm startMm,
            Vec3Mm endMm,
            IReadOnlyList<long> connectedAtStartIds = null,
            IReadOnlyList<long> connectedAtEndIds = null)
        {
            Id = id;
            StartMm = startMm;
            EndMm = endMm;
            ConnectedAtStartIds = connectedAtStartIds ?? Array.Empty<long>();
            ConnectedAtEndIds = connectedAtEndIds ?? Array.Empty<long>();
        }

        public Vec3Mm GetEnd(int endIndex) => endIndex == 0 ? StartMm : EndMm;
    }

    public sealed class SlopedPipeUpdate
    {
        public long Id { get; }
        public Vec3Mm NewStartMm { get; }
        public Vec3Mm NewEndMm { get; }
        public int RunIndex { get; }

        public SlopedPipeUpdate(long id, Vec3Mm newStartMm, Vec3Mm newEndMm, int runIndex)
        {
            Id = id;
            NewStartMm = newStartMm;
            NewEndMm = newEndMm;
            RunIndex = runIndex;
        }
    }

    /// <summary>
    /// Orders selected pipe segments into connected non-branching runs (via real MEP connections or
    /// coincident endpoints within 1 mm), rejects branches and loops with AMBIGUOUS_RUN, and chains
    /// sloped elevations only within each connected run from its first open end.
    /// </summary>
    public static class SlopeRunPlanner
    {
        public const double DefaultCoincidentToleranceMm = 1.0;

        private struct NeighborLink : IEquatable<NeighborLink>
        {
            public int PipeIndex;
            public int NeighborEnd; // 0 = StartMm, 1 = EndMm

            public NeighborLink(int pipeIndex, int neighborEnd)
            {
                PipeIndex = pipeIndex;
                NeighborEnd = neighborEnd;
            }

            public bool Equals(NeighborLink other) =>
                PipeIndex == other.PipeIndex && NeighborEnd == other.NeighborEnd;

            public override bool Equals(object obj) => obj is NeighborLink other && Equals(other);
            public override int GetHashCode() => (PipeIndex * 397) ^ NeighborEnd;
        }

        public static bool TryPlan(
            IReadOnlyList<PipeSegmentInput> pipes,
            double slopePermille,
            out List<SlopedPipeUpdate> updates,
            out ToolResult error,
            double coincidentToleranceMm = DefaultCoincidentToleranceMm)
        {
            updates = new List<SlopedPipeUpdate>();
            error = null;

            if (pipes == null || pipes.Count == 0)
                return true;

            int n = pipes.Count;
            var indexById = new Dictionary<long, int>(n);
            for (int i = 0; i < n; i++)
            {
                if (!indexById.ContainsKey(pipes[i].Id))
                    indexById[pipes[i].Id] = i;
            }

            // For each pipe i and end e (0 or 1), store adjacent (pipeIndex, neighborEnd).
            var endNeighbors = new HashSet<NeighborLink>[n][];
            for (int i = 0; i < n; i++)
            {
                endNeighbors[i] = new[]
                {
                    new HashSet<NeighborLink>(),
                    new HashSet<NeighborLink>()
                };
            }

            // 1. Add explicit real connections discovered via Revit ConnectorManager (including across fittings).
            for (int i = 0; i < n; i++)
            {
                AddExplicitConnections(pipes, i, endIndex: 0, pipes[i].ConnectedAtStartIds, indexById, endNeighbors);
                AddExplicitConnections(pipes, i, endIndex: 1, pipes[i].ConnectedAtEndIds, indexById, endNeighbors);
            }

            // 2. Add coincident endpoint connections within tolerance (1 mm).
            double tolSq = coincidentToleranceMm * coincidentToleranceMm;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    for (int ei = 0; ei < 2; ei++)
                    {
                        Vec3Mm pi = pipes[i].GetEnd(ei);
                        for (int ej = 0; ej < 2; ej++)
                        {
                            Vec3Mm pj = pipes[j].GetEnd(ej);
                            if (DistSq3D(pi, pj) <= tolSq)
                            {
                                endNeighbors[i][ei].Add(new NeighborLink(j, ej));
                                endNeighbors[j][ej].Add(new NeighborLink(i, ei));
                            }
                        }
                    }
                }
            }

            // 3. Detect branches: any pipe end connected to >1 other pipe, or a pipe touching >2 distinct neighbors.
            var branchIds = new List<long>();
            for (int i = 0; i < n; i++)
            {
                int deg0 = endNeighbors[i][0].Select(l => l.PipeIndex).Distinct().Count();
                int deg1 = endNeighbors[i][1].Select(l => l.PipeIndex).Distinct().Count();
                if (deg0 > 1 || deg1 > 1)
                {
                    branchIds.Add(pipes[i].Id);
                }
            }

            if (branchIds.Count > 0)
            {
                string listed = string.Join(", ", branchIds.Take(10));
                error = ToolResult.Error(
                    "AMBIGUOUS_RUN",
                    $"Branch detected inside the selected pipes (at pipe id(s): {listed}); cannot unambiguously slope a branched selection.",
                    "Nothing was changed in the model. Select one unbranched pipe run at a time and retry.",
                    new JObject { ["branchPipeIds"] = new JArray(branchIds) });
                return false;
            }

            // 4. Partition into connected components in input order; reject loops and walk each simple path.
            var visited = new bool[n];
            int runIndex = 0;
            double ratio = slopePermille / 1000.0;

            for (int seed = 0; seed < n; seed++)
            {
                if (visited[seed]) continue;

                // BFS to gather component
                var comp = new List<int>();
                var q = new Queue<int>();
                visited[seed] = true;
                q.Enqueue(seed);

                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    comp.Add(cur);
                    for (int e = 0; e < 2; e++)
                    {
                        foreach (NeighborLink link in endNeighbors[cur][e])
                        {
                            if (!visited[link.PipeIndex])
                            {
                                visited[link.PipeIndex] = true;
                                q.Enqueue(link.PipeIndex);
                            }
                        }
                    }
                }

                // Single pipe: always start at its StartMm (end 0) and slope to EndMm (end 1).
                if (comp.Count == 1)
                {
                    int idx = comp[0];
                    PipeSegmentInput seg = pipes[idx];
                    double horiz = DistXY(seg.StartMm, seg.EndMm);
                    double z0 = seg.StartMm.Z;
                    double z1 = z0 + horiz * ratio;
                    updates.Add(new SlopedPipeUpdate(
                        seg.Id,
                        new Vec3Mm(seg.StartMm.X, seg.StartMm.Y, z0),
                        new Vec3Mm(seg.EndMm.X, seg.EndMm.Y, z1),
                        runIndex++));
                    continue;
                }

                // Multi-pipe component: find endpoint pipes (pipes with an open end).
                var openEndPipes = new List<(int PipeIndex, int OpenEnd)>();
                foreach (int idx in comp.OrderBy(i => i))
                {
                    bool open0 = endNeighbors[idx][0].Count == 0;
                    bool open1 = endNeighbors[idx][1].Count == 0;
                    if (open0) openEndPipes.Add((idx, 0));
                    else if (open1) openEndPipes.Add((idx, 1));
                }

                if (openEndPipes.Count == 0)
                {
                    long[] loopIds = comp.OrderBy(i => i).Select(i => pipes[i].Id).ToArray();
                    error = ToolResult.Error(
                        "AMBIGUOUS_RUN",
                        $"Loop detected in the selected pipes (pipe ids: {string.Join(", ", loopIds.Take(10))}); a closed loop has no open start end for sloping.",
                        "Nothing was changed in the model. Exclude at least one pipe to break the loop and retry.",
                        new JObject { ["loopPipeIds"] = new JArray(loopIds) });
                    return false;
                }

                // Start at the first open end in input order and walk the chain.
                var start = openEndPipes[0];
                int curIdx = start.PipeIndex;
                int entryEnd = start.OpenEnd;
                double currentZ = pipes[curIdx].GetEnd(entryEnd).Z;
                var walked = new HashSet<int>();

                while (true)
                {
                    if (!walked.Add(curIdx))
                        break;

                    PipeSegmentInput seg = pipes[curIdx];
                    int exitEnd = 1 - entryEnd;
                    Vec3Mm entryPt = seg.GetEnd(entryEnd);
                    Vec3Mm exitPt = seg.GetEnd(exitEnd);

                    double horiz = DistXY(entryPt, exitPt);
                    double nextZ = currentZ + horiz * ratio;

                    Vec3Mm newStart = entryEnd == 0
                        ? new Vec3Mm(seg.StartMm.X, seg.StartMm.Y, currentZ)
                        : new Vec3Mm(seg.StartMm.X, seg.StartMm.Y, nextZ);
                    Vec3Mm newEnd = entryEnd == 0
                        ? new Vec3Mm(seg.EndMm.X, seg.EndMm.Y, nextZ)
                        : new Vec3Mm(seg.EndMm.X, seg.EndMm.Y, currentZ);

                    updates.Add(new SlopedPipeUpdate(seg.Id, newStart, newEnd, runIndex));

                    // Advance across exitEnd if connected to another unwalked pipe.
                    NeighborLink? nextLink = null;
                    foreach (NeighborLink cand in endNeighbors[curIdx][exitEnd])
                    {
                        if (!walked.Contains(cand.PipeIndex))
                        {
                            nextLink = cand;
                            break;
                        }
                    }

                    if (!nextLink.HasValue)
                        break;

                    Vec3Mm nextEntryPt = pipes[nextLink.Value.PipeIndex].GetEnd(nextLink.Value.NeighborEnd);
                    double gapXY = DistXY(exitPt, nextEntryPt);
                    currentZ = gapXY <= coincidentToleranceMm
                        ? nextZ
                        : nextZ + gapXY * ratio;

                    curIdx = nextLink.Value.PipeIndex;
                    entryEnd = nextLink.Value.NeighborEnd;
                }

                runIndex++;
            }

            return true;
        }

        private static void AddExplicitConnections(
            IReadOnlyList<PipeSegmentInput> pipes,
            int pipeIndex,
            int endIndex,
            IReadOnlyList<long> connectedIds,
            Dictionary<long, int> indexById,
            HashSet<NeighborLink>[][] endNeighbors)
        {
            if (connectedIds == null) return;
            long selfId = pipes[pipeIndex].Id;

            foreach (long otherId in connectedIds)
            {
                if (otherId == selfId) continue;
                if (!indexById.TryGetValue(otherId, out int otherIndex)) continue;

                // Determine which end of otherPipe connects back to selfId.
                PipeSegmentInput other = pipes[otherIndex];
                bool atOtherStart = other.ConnectedAtStartIds.Contains(selfId);
                bool atOtherEnd = other.ConnectedAtEndIds.Contains(selfId);

                int otherEnd;
                if (atOtherStart && !atOtherEnd)
                {
                    otherEnd = 0;
                }
                else if (atOtherEnd && !atOtherStart)
                {
                    otherEnd = 1;
                }
                else
                {
                    Vec3Mm selfPt = pipes[pipeIndex].GetEnd(endIndex);
                    double d0 = DistSq3D(selfPt, other.StartMm);
                    double d1 = DistSq3D(selfPt, other.EndMm);
                    otherEnd = d0 <= d1 ? 0 : 1;
                }

                endNeighbors[pipeIndex][endIndex].Add(new NeighborLink(otherIndex, otherEnd));
                endNeighbors[otherIndex][otherEnd].Add(new NeighborLink(pipeIndex, endIndex));
            }
        }

        private static double DistSq3D(Vec3Mm a, Vec3Mm b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double dz = b.Z - a.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        private static double DistXY(Vec3Mm a, Vec3Mm b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
