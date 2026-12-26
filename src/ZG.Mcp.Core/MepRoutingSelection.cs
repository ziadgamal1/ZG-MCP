using System;
using System.Collections.Generic;
using System.Linq;

namespace ZG.Mcp.Core
{
    public enum MepRouteDomain
    {
        Piping,
        Hvac,
        CableTray,
        Conduit,
        Other
    }

    /// <summary>
    /// Plain-data representation of a single Revit RoutingPreferenceRule in the Elbows group.
    /// </summary>
    public sealed class MepElbowRule
    {
        public bool HasValidPart { get; }
        public double? MinSizeMm { get; }
        public double? MaxSizeMm { get; }

        public MepElbowRule(bool hasValidPart, double? minSizeMm = null, double? maxSizeMm = null)
        {
            HasValidPart = hasValidPart;
            MinSizeMm = minSizeMm;
            MaxSizeMm = maxSizeMm;
        }

        public bool MatchesSizeMm(double sizeMm)
        {
            if (MinSizeMm.HasValue && sizeMm < MinSizeMm.Value - 1e-4)
                return false;
            if (MaxSizeMm.HasValue && sizeMm > MaxSizeMm.Value + 1e-4)
                return false;
            return true;
        }
    }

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
        public IReadOnlyList<MepElbowRule> ElbowRules { get; }

        public MepTypeCandidate(long id, string name, string shortName, MepShapeKind? shape, bool hasValidElbowRule)
            : this(id, name, shortName, shape, hasValidElbowRule, null)
        {
        }

        public MepTypeCandidate(
            long id,
            string name,
            string shortName,
            MepShapeKind? shape,
            IReadOnlyList<MepElbowRule> elbowRules)
            : this(id, name, shortName, shape, MepRoutingSelection.HasApplicableElbowRule(elbowRules, null), elbowRules)
        {
        }

        private MepTypeCandidate(
            long id,
            string name,
            string shortName,
            MepShapeKind? shape,
            bool hasValidElbowRule,
            IReadOnlyList<MepElbowRule> elbowRules)
        {
            Id = id;
            Name = name ?? string.Empty;
            ShortName = shortName ?? string.Empty;
            Shape = shape;
            HasValidElbowRule = hasValidElbowRule;
            ElbowRules = elbowRules;
        }

        public bool HasValidElbowRuleForSize(MepSizeSpec size)
        {
            if (ElbowRules != null)
                return MepRoutingSelection.HasApplicableElbowRule(ElbowRules, size);
            return HasValidElbowRule;
        }
    }

    /// <summary>
    /// Pure selection and validation logic for automatic duct/pipe type choice, size/domain compatibility,
    /// and size-aware NO_FITTING suggestions.
    /// </summary>
    public static class MepRoutingSelection
    {
        public static bool HasApplicableElbowRule(IReadOnlyList<MepElbowRule> rules, MepSizeSpec size)
        {
            if (rules == null || rules.Count == 0)
                return false;

            if (size == null)
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    if (rules[i] != null && rules[i].HasValidPart)
                        return true;
                }
                return false;
            }

            double targetMm = size.NominalMaxDimensionMm;
            for (int i = 0; i < rules.Count; i++)
            {
                MepElbowRule rule = rules[i];
                if (rule == null) continue;
                if (rule.MatchesSizeMm(targetMm))
                    return rule.HasValidPart;
            }

            return false;
        }

        public static MepTypeCandidate SelectAutoType(
            IReadOnlyList<MepTypeCandidate> candidates,
            MepShapeKind? desiredShape,
            bool routeHasBend,
            MepSizeSpec size = null)
        {
            if (candidates == null || candidates.Count == 0)
                return null;

            List<MepTypeCandidate> pool = desiredShape.HasValue
                ? candidates.Where(c => c != null && c.Shape == desiredShape.Value).ToList()
                : candidates.Where(c => c != null).ToList();

            // Never fall back to a type of a different shape.
            if (pool.Count == 0)
                return null;

            if (routeHasBend)
            {
                MepTypeCandidate withElbow = pool.FirstOrDefault(c => c.HasValidElbowRuleForSize(size));
                if (withElbow != null)
                    return withElbow;
            }

            return pool[0];
        }

        public static ToolResult BuildMissingShapeError(
            MepShapeKind desiredShape,
            IReadOnlyList<MepTypeCandidate> candidates,
            string docTitle)
        {
            var valid = candidates?.Where(c => c != null).ToList() ?? new List<MepTypeCandidate>();
            if (valid.Count == 0)
            {
                return ToolResult.Error(
                    "TYPE_NOT_FOUND",
                    $"No {desiredShape} duct type is loaded in '{docTitle}' (no duct types are loaded).",
                    $"Load a {desiredShape} duct type into the Revit model first.");
            }

            List<string> loadedShapes = valid
                .Where(c => c.Shape.HasValue)
                .Select(c => c.Shape.Value.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> loadedNames = valid
                .Select(c => c.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToList();

            string shapesText = loadedShapes.Count > 0 ? string.Join(", ", loadedShapes) : "unknown";
            string namesText = loadedNames.Count > 0 ? string.Join(", ", loadedNames) : "(none)";

            return ToolResult.Error(
                "TYPE_NOT_FOUND",
                $"No {desiredShape} duct type is loaded in '{docTitle}'. Loaded shapes: {shapesText} ({namesText}).",
                $"Load a {desiredShape} duct type or pass an explicit 'ductType' matching one of the loaded types: {namesText}.");
        }

        public static List<string> GetElbowCapableTypeNames(
            IReadOnlyList<MepTypeCandidate> candidates,
            MepShapeKind? shape,
            int maxCount = 5,
            MepSizeSpec size = null)
        {
            if (candidates == null || candidates.Count == 0 || maxCount <= 0)
                return new List<string>();

            var result = new List<string>(maxCount);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (MepTypeCandidate c in candidates)
            {
                if (c == null || !c.HasValidElbowRuleForSize(size) || string.IsNullOrWhiteSpace(c.Name))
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

        /// <summary>
        /// Validates domain-specific type and size arguments for route_between before planning.
        /// Rejects ductType/pipeType outside their own domain (including cable tray and conduit)
        /// and rectangular sizes on pipe or conduit routes.
        /// </summary>
        public static ToolResult ValidateRouteDomainArgs(
            MepRouteDomain domain,
            string ductTypeArg,
            string pipeTypeArg,
            MepSizeSpec explicitSize)
        {
            if (!string.IsNullOrWhiteSpace(ductTypeArg) && domain != MepRouteDomain.Hvac)
            {
                string fix = domain == MepRouteDomain.Piping
                    ? "Use 'pipeType' for piping routes."
                    : "Omit 'ductType' for non-HVAC routes.";
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    $"'ductType' only applies to HVAC duct routes, not {domain} routes.",
                    fix);
            }

            if (!string.IsNullOrWhiteSpace(pipeTypeArg) && domain != MepRouteDomain.Piping)
            {
                string fix = domain == MepRouteDomain.Hvac
                    ? "Use 'ductType' for HVAC duct routes."
                    : "Omit 'pipeType' for non-piping routes.";
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    $"'pipeType' only applies to piping routes, not {domain} routes.",
                    fix);
            }

            if (explicitSize != null &&
                explicitSize.Shape != MepShapeKind.Round &&
                (domain == MepRouteDomain.Piping || domain == MepRouteDomain.Conduit))
            {
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    $"Rectangular size ({explicitSize.WidthMm}x{explicitSize.HeightMm} mm) is not valid for a {domain} route.",
                    "Pass a round diameter such as 'Ø100', '4\"', or diameterMm: 100.");
            }

            return null;
        }

        /// <summary>
        /// Validates that a requested size's cross-section matches a duct/element type profile:
        /// round types require a round diameter; rectangular and oval types require width x height.
        /// </summary>
        public static ToolResult ValidateSizeAgainstProfile(MepSizeSpec size, MepShapeKind typeProfile, string typeLabel)
        {
            if (size == null)
                return null;

            string label = string.IsNullOrWhiteSpace(typeLabel) ? typeProfile.ToString() : typeLabel;

            if (typeProfile == MepShapeKind.Round && size.Shape != MepShapeKind.Round)
            {
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    $"Rectangular/2D size ({size.WidthMm}x{size.HeightMm} mm) is incompatible with round type '{label}'.",
                    "Pass a round diameter (e.g. 'Ø200' or diameterMm: 200) or choose a rectangular/oval type.");
            }

            if ((typeProfile == MepShapeKind.Rectangular || typeProfile == MepShapeKind.Oval) &&
                size.Shape == MepShapeKind.Round)
            {
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    $"Round size (Ø{size.DiameterMm} mm) is incompatible with {typeProfile} type '{label}'.",
                    "Pass width x height (e.g. '300x200' or widthMm+heightMm) or choose a round type.");
            }

            return null;
        }
    }

    /// <summary>
    /// Plain-data element type entry for pure id/name conflict and ambiguity resolution.
    /// </summary>
    public sealed class NamedTypeCandidate
    {
        public long Id { get; }
        public string FamilyName { get; }
        public string ShortName { get; }
        public string FullLabel { get; }

        public NamedTypeCandidate(long id, string familyName, string shortName)
        {
            Id = id;
            FamilyName = familyName ?? string.Empty;
            ShortName = shortName ?? string.Empty;
            FullLabel = string.IsNullOrWhiteSpace(FamilyName) ? ShortName : $"{FamilyName}: {ShortName}";
        }

        public bool MatchesName(string trimmedName)
        {
            if (string.IsNullOrWhiteSpace(trimmedName))
                return false;
            if (FullLabel.Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                return true;
            if (ShortName.Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(FamilyName) &&
                $"{FamilyName} {ShortName}".Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }
    }

    /// <summary>
    /// Pure ElementType resolution enforcing:
    /// - conflicting typeId + typeName -> INVALID_PARAMS error;
    /// - ambiguous short name matching multiple types -> AMBIGUOUS_TYPE listing full 'Family: Type' names.
    /// </summary>
    public static class ElementTypeResolver
    {
        public static NamedTypeCandidate Resolve(
            IReadOnlyList<NamedTypeCandidate> candidates,
            long? typeId,
            string typeName,
            string typeKindLabel,
            string docTitle,
            out ToolResult error)
        {
            error = null;
            var list = candidates?.Where(c => c != null).ToList() ?? new List<NamedTypeCandidate>();
            string trimmedName = string.IsNullOrWhiteSpace(typeName) ? null : typeName.Trim();

            if (typeId.HasValue)
            {
                NamedTypeCandidate byId = list.FirstOrDefault(c => c.Id == typeId.Value);
                if (byId == null)
                {
                    List<string> top = list.Take(5).Select(c => c.FullLabel).ToList();
                    error = ToolResult.Error(
                        "TYPE_NOT_FOUND",
                        $"Type id {typeId.Value} not found for {typeKindLabel}.",
                        $"Available types: {(top.Count > 0 ? string.Join(", ", top) : "(none loaded)")}.");
                    return null;
                }

                if (trimmedName != null && !byId.MatchesName(trimmedName))
                {
                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Conflicting type arguments: id {typeId.Value} resolves to '{byId.FullLabel}', which does not match name '{trimmedName}'.",
                        "Pass either the type id or a matching type name, not conflicting values.");
                    return null;
                }

                return byId;
            }

            if (trimmedName == null)
            {
                if (list.Count > 0)
                    return list[0];

                error = ToolResult.Error(
                    "TYPE_NOT_FOUND",
                    $"No {typeKindLabel} loaded in '{docTitle}'.",
                    "Load a suitable family into the Revit model first.");
                return null;
            }

            // 1. Exact "Family: Type"
            List<NamedTypeCandidate> fullMatches = list
                .Where(c => c.FullLabel.Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (fullMatches.Count == 1)
                return fullMatches[0];
            if (fullMatches.Count > 1)
            {
                string listed = string.Join(", ", fullMatches.Select(m => $"{m.FullLabel} (id {m.Id})"));
                error = ToolResult.Error(
                    "AMBIGUOUS_TYPE",
                    $"Type name '{trimmedName}' matches {fullMatches.Count} types: {listed}.",
                    "Pass the numeric type id to disambiguate.");
                return null;
            }

            // 2. Exact short type name — reject if ambiguous across families
            List<NamedTypeCandidate> shortMatches = list
                .Where(c => c.ShortName.Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (shortMatches.Count == 1)
                return shortMatches[0];
            if (shortMatches.Count > 1)
            {
                string listed = string.Join(", ", shortMatches.Select(m => m.FullLabel));
                error = ToolResult.Error(
                    "AMBIGUOUS_TYPE",
                    $"Type name '{trimmedName}' matches {shortMatches.Count} types: {listed}.",
                    $"Specify the full 'Family: Type' name (one of: {listed}) or pass the numeric type id.");
                return null;
            }

            // 3. "Family Type" (space separated)
            List<NamedTypeCandidate> spaceMatches = list
                .Where(c => !string.IsNullOrWhiteSpace(c.FamilyName) &&
                            $"{c.FamilyName} {c.ShortName}".Equals(trimmedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (spaceMatches.Count == 1)
                return spaceMatches[0];
            if (spaceMatches.Count > 1)
            {
                string listed = string.Join(", ", spaceMatches.Select(m => m.FullLabel));
                error = ToolResult.Error(
                    "AMBIGUOUS_TYPE",
                    $"Type name '{trimmedName}' matches {spaceMatches.Count} types: {listed}.",
                    $"Specify the full 'Family: Type' name (one of: {listed}) or pass the numeric type id.");
                return null;
            }

            List<string> closest = ModellingMath.FindClosestNames(trimmedName, list.Select(c => c.FullLabel), 5);
            string suggest = closest.Count > 0 ? string.Join(", ", closest) : "(none loaded)";
            error = ToolResult.Error(
                "TYPE_NOT_FOUND",
                $"Type '{trimmedName}' not found.",
                $"Closest existing types: {suggest}.");
            return null;
        }
    }

    /// <summary>
    /// Plain-data snapshot of a connected peer connector read after regeneration.
    /// </summary>
    public sealed class EndpointConnectorPeer
    {
        public long OwnerId { get; }
        public int ConnectorId { get; }
        public Vec3Mm PointMm { get; }

        public EndpointConnectorPeer(long ownerId, int connectorId, Vec3Mm pointMm)
        {
            OwnerId = ownerId;
            ConnectorId = connectorId;
            PointMm = pointMm;
        }
    }

    /// <summary>
    /// Plain-data snapshot of an endpoint or route-leg connector read after regeneration.
    /// </summary>
    public sealed class EndpointConnectorSnapshot
    {
        public long OwnerId { get; }
        public int ConnectorId { get; }
        public Vec3Mm PointMm { get; }
        public IReadOnlyList<EndpointConnectorPeer> ConnectedPeers { get; }

        public EndpointConnectorSnapshot(
            long ownerId,
            int connectorId,
            Vec3Mm pointMm,
            IReadOnlyList<EndpointConnectorPeer> connectedPeers)
        {
            OwnerId = ownerId;
            ConnectorId = connectorId;
            PointMm = pointMm;
            ConnectedPeers = connectedPeers ?? Array.Empty<EndpointConnectorPeer>();
        }
    }

    public sealed class EndpointTruthResult
    {
        public bool Connected { get; }
        public double? GapMm { get; }
        public string Warning { get; }

        public EndpointTruthResult(bool connected, double? gapMm, string warning)
        {
            Connected = connected;
            GapMm = gapMm;
            Warning = warning;
        }
    }

    /// <summary>
    /// Verifies post-regenerate endpoint connection truth:
    /// - Connected only when the two connectors are joined directly to each other or through the same new fitting.
    /// - Measures actual post-regenerate gap; returns null when either connector is unavailable (never -1 or 0).
    /// </summary>
    public static class EndpointTruthEvaluator
    {
        public static EndpointTruthResult Evaluate(
            EndpointConnectorSnapshot existingConn,
            EndpointConnectorSnapshot legConn,
            long? newFittingId,
            bool subTransactionCommitted,
            string endLabel,
            long endElementId,
            string attemptError)
        {
            if (existingConn == null || legConn == null)
            {
                string reason = string.IsNullOrWhiteSpace(attemptError)
                    ? "connector could not be re-acquired after regeneration"
                    : attemptError;
                return new EndpointTruthResult(
                    connected: false,
                    gapMm: null,
                    warning: $"Route {endLabel} endpoint (element {endElementId}) was not connected; gap is unavailable ({reason}).");
            }

            // 1. Check direct mutual connection between existingConn and legConn.
            EndpointConnectorPeer directFromExisting = FindPeer(existingConn, legConn.OwnerId, legConn.ConnectorId);
            EndpointConnectorPeer directFromLeg = FindPeer(legConn, existingConn.OwnerId, existingConn.ConnectorId);
            if (directFromExisting != null && directFromLeg != null)
            {
                double gapMm = Math.Round(Distance3D(existingConn.PointMm, legConn.PointMm), 2);
                return new EndpointTruthResult(connected: true, gapMm: gapMm, warning: null);
            }

            // 2. Check connection through the same committed new fitting.
            if (subTransactionCommitted && newFittingId.HasValue)
            {
                EndpointConnectorPeer existingToFit = FindPeerByOwner(existingConn, newFittingId.Value);
                EndpointConnectorPeer legToFit = FindPeerByOwner(legConn, newFittingId.Value);
                if (existingToFit != null && legToFit != null)
                {
                    double gapA = Distance3D(existingConn.PointMm, existingToFit.PointMm);
                    double gapB = Distance3D(legConn.PointMm, legToFit.PointMm);
                    double gapMm = Math.Round(Math.Max(gapA, gapB), 2);
                    return new EndpointTruthResult(connected: true, gapMm: gapMm, warning: null);
                }
            }

            // 3. Not mutually connected: measure real final gap between the two connectors (even if 0.0).
            double finalGapMm = Math.Round(Distance3D(existingConn.PointMm, legConn.PointMm), 2);
            string detail = string.IsNullOrWhiteSpace(attemptError) ? string.Empty : $" ({attemptError})";
            return new EndpointTruthResult(
                connected: false,
                gapMm: finalGapMm,
                warning: $"Route {endLabel} endpoint (element {endElementId}) was not connected; gap is {finalGapMm} mm{detail}.");
        }

        private static EndpointConnectorPeer FindPeer(EndpointConnectorSnapshot snap, long peerOwnerId, int peerConnectorId)
        {
            for (int i = 0; i < snap.ConnectedPeers.Count; i++)
            {
                EndpointConnectorPeer p = snap.ConnectedPeers[i];
                if (p != null && p.OwnerId == peerOwnerId && p.ConnectorId == peerConnectorId)
                    return p;
            }
            return null;
        }

        private static EndpointConnectorPeer FindPeerByOwner(EndpointConnectorSnapshot snap, long peerOwnerId)
        {
            for (int i = 0; i < snap.ConnectedPeers.Count; i++)
            {
                EndpointConnectorPeer p = snap.ConnectedPeers[i];
                if (p != null && p.OwnerId == peerOwnerId)
                    return p;
            }
            return null;
        }

        private static double Distance3D(Vec3Mm a, Vec3Mm b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double dz = b.Z - a.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
