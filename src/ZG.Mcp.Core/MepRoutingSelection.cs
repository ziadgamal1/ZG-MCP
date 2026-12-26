using System;
using System.Collections.Generic;
using System.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Plain-data snapshot of a Revit DuctType or PipeType for elbow-aware selection and suggestions.
    /// </summary>
    public sealed class MepTypeCandidate
    {
        public long Id { get; }
        public string Name { get; }
        public string ShortName { get; }
        public MepShapeKind? Shape { get; }
        public bool HasValidElbowRule { get; }

        public MepTypeCandidate(long id, string name, string shortName, MepShapeKind? shape, bool hasValidElbowRule)
        {
            Id = id;
            Name = name ?? string.Empty;
            ShortName = shortName ?? string.Empty;
            Shape = shape;
            HasValidElbowRule = hasValidElbowRule;
        }
    }

    /// <summary>
    /// Pure selection logic for automatic duct/pipe type choice and NO_FITTING suggestions.
    /// </summary>
    public static class MepRoutingSelection
    {
        public static MepTypeCandidate SelectAutoType(
            IReadOnlyList<MepTypeCandidate> candidates,
            MepShapeKind? desiredShape,
            bool routeHasBend)
        {
            if (candidates == null || candidates.Count == 0)
                return null;

            List<MepTypeCandidate> pool = desiredShape.HasValue
                ? candidates.Where(c => c != null && c.Shape == desiredShape.Value).ToList()
                : candidates.Where(c => c != null).ToList();

            if (pool.Count == 0)
                pool = candidates.Where(c => c != null).ToList();

            if (pool.Count == 0)
                return null;

            if (routeHasBend)
            {
                MepTypeCandidate withElbow = pool.FirstOrDefault(c => c.HasValidElbowRule);
                if (withElbow != null)
                    return withElbow;
            }

            return pool[0];
        }

        public static List<string> GetElbowCapableTypeNames(
            IReadOnlyList<MepTypeCandidate> candidates,
            MepShapeKind? shape,
            int maxCount = 5)
        {
            if (candidates == null || candidates.Count == 0 || maxCount <= 0)
                return new List<string>();

            var result = new List<string>(maxCount);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (MepTypeCandidate c in candidates)
            {
                if (c == null || !c.HasValidElbowRule || string.IsNullOrWhiteSpace(c.Name))
                    continue;
                if (shape.HasValue && c.Shape != shape.Value)
                    continue;
                if (seen.Add(c.Name))
                {
                    result.Add(c.Name);
                    if (result.Count >= maxCount)
                        break;
                }
            }

            return result;
        }

        public static string BuildNoFittingFix(
            string defaultFix,
            IReadOnlyList<string> elbowCapableTypes,
            string typeArgName)
        {
            if (elbowCapableTypes != null && elbowCapableTypes.Count > 0)
            {
                return $"Use '{typeArgName}' with a type that has elbow routing rules: {string.Join(", ", elbowCapableTypes)}.";
            }

            return defaultFix;
        }
    }
}
