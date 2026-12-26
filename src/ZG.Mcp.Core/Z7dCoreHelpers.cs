using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class TagSkipInfo
    {
        public long ElementId { get; }
        public string Reason { get; }

        public TagSkipInfo(long elementId, string reason)
        {
            ElementId = elementId;
            Reason = reason ?? string.Empty;
        }
    }

    /// <summary>
    /// Evaluates tag_elements and create_room_tags batch outcomes:
    /// - 0 tags created and >= 1 failure -> TAG_FAILED error with failure reasons.
    /// - 0 tags created and 0 failures (all already tagged) -> Ok with 0 new tags.
    /// - >= 1 tags created -> Ok (with warning if any elements failed).
    /// </summary>
    public static class TagBatchEvaluator
    {
        public static ToolResult BuildResult(
            string viewName,
            IReadOnlyList<long> tagIds,
            IReadOnlyList<TagSkipInfo> alreadyTagged,
            IReadOnlyList<TagSkipInfo> failed,
            List<string> warnings)
        {
            var idsArr = new JArray(tagIds ?? Array.Empty<long>());
            var skippedArr = new JArray();

            int alreadyCount = alreadyTagged?.Count ?? 0;
            int failCount = failed?.Count ?? 0;

            if (alreadyTagged != null)
            {
                foreach (TagSkipInfo item in alreadyTagged)
                {
                    skippedArr.Add(new JObject
                    {
                        ["elementId"] = item.ElementId,
                        ["status"] = "already_tagged",
                        ["reason"] = item.Reason
                    });
                }
            }

            if (failed != null)
            {
                foreach (TagSkipInfo item in failed)
                {
                    skippedArr.Add(new JObject
                    {
                        ["elementId"] = item.ElementId,
                        ["status"] = "failed",
                        ["reason"] = item.Reason
                    });
                }
            }

            var data = new JObject
            {
                ["ids"] = idsArr,
                ["tagIds"] = idsArr,
                ["taggedCount"] = idsArr.Count,
                ["alreadyTaggedCount"] = alreadyCount,
                ["failedCount"] = failCount,
                ["skippedCount"] = skippedArr.Count,
                ["skipped"] = skippedArr
            };

            if (idsArr.Count == 0 && failCount > 0)
            {
                string reasons = string.Join("; ", failed.Take(5).Select(f => $"element {f.ElementId}: {f.Reason}"));
                if (failCount > 5)
                    reasons += $" (+{failCount - 5} more)";

                return ToolResult.Error(
                    "TAG_FAILED",
                    $"Created 0 tag(s) in '{viewName}'; {failCount} element(s) failed: {reasons}.",
                    "Load an appropriate tag family for the category (or pass a valid tagType), ensure rooms/areas/spaces are placed, and verify elements are visible in the target view.",
                    data);
            }

            if (idsArr.Count == 0 && alreadyCount > 0)
            {
                return ToolResult.Ok(
                    $"0 new tag(s) created in '{viewName}': all {alreadyCount} element(s) are already tagged (pass retag:true to add duplicates).",
                    data,
                    warnings);
            }

            if (failCount > 0 && warnings != null)
            {
                warnings.Add($"{failCount} element(s) could not be tagged (see data.skipped).");
            }

            return ToolResult.Ok(
                $"Created {idsArr.Count} tag(s) in '{viewName}' ({alreadyCount} already tagged, {failCount} failed).",
                data,
                warnings);
        }
    }

    public sealed class ElectricalConnectorInfo
    {
        public string SystemType { get; }
        public bool IsConnected { get; }
        public bool IsOnCircuit { get; }
        public double? VoltageV { get; }
        public int? Poles { get; }

        public ElectricalConnectorInfo(string systemType, bool isConnected, bool isOnCircuit, double? voltageV, int? poles)
        {
            SystemType = systemType ?? string.Empty;
            IsConnected = isConnected;
            IsOnCircuit = isOnCircuit;
            VoltageV = voltageV;
            Poles = poles;
        }
    }

    public sealed class CircuitElementInfo
    {
        public long ElementId { get; }
        public string Name { get; }
        public IReadOnlyList<ElectricalConnectorInfo> Connectors { get; }

        public CircuitElementInfo(long elementId, string name, IReadOnlyList<ElectricalConnectorInfo> connectors)
        {
            ElementId = elementId;
            Name = name ?? string.Empty;
            Connectors = connectors ?? Array.Empty<ElectricalConnectorInfo>();
        }
    }

    public sealed class CircuitPanelInfo
    {
        public long PanelId { get; }
        public string Name { get; }
        public bool HasDistributionSystem { get; }
        public string DistributionSystemName { get; }
        public IReadOnlyList<double> AllowedVoltagesV { get; }

        public CircuitPanelInfo(
            long panelId,
            string name,
            bool hasDistributionSystem,
            string distributionSystemName,
            IReadOnlyList<double> allowedVoltagesV)
        {
            PanelId = panelId;
            Name = name ?? string.Empty;
            HasDistributionSystem = hasDistributionSystem;
            DistributionSystemName = distributionSystemName ?? string.Empty;
            AllowedVoltagesV = allowedVoltagesV ?? Array.Empty<double>();
        }
    }

    /// <summary>
    /// Pure validation for assign_circuit: system type normalization, open matching connector check,
    /// already-circuited check, and voltage compatibility across elements and optional panel.
    /// </summary>
    public static class ElectricalCircuitValidator
    {
        private static readonly Dictionary<string, string> SystemTypeAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["power"] = "PowerCircuit",
                ["powercircuit"] = "PowerCircuit",
                ["power_circuit"] = "PowerCircuit",
                ["powerbalanced"] = "PowerBalanced",
                ["power_balanced"] = "PowerBalanced",
                ["powerunbalanced"] = "PowerUnBalanced",
                ["power_unbalanced"] = "PowerUnBalanced",
                ["data"] = "Data",
                ["telephone"] = "Telephone",
                ["security"] = "Security",
                ["firealarm"] = "FireAlarm",
                ["fire_alarm"] = "FireAlarm",
                ["fire alarm"] = "FireAlarm",
                ["nursecall"] = "NurseCall",
                ["nurse_call"] = "NurseCall",
                ["nurse call"] = "NurseCall",
                ["controls"] = "Controls",
                ["communication"] = "Communication"
            };

        public static bool TryNormalizeSystemType(string raw, out string canonical, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                canonical = "PowerCircuit";
                return true;
            }

            if (SystemTypeAliases.TryGetValue(raw.Trim(), out canonical))
                return true;

            error = $"Unknown electrical systemType '{raw}'. Valid values: Power, Data, Telephone, Security, FireAlarm, NurseCall, Controls, Communication.";
            return false;
        }

        public static bool IsPowerSystemType(string canonicalSystemType)
        {
            return string.Equals(canonicalSystemType, "PowerCircuit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(canonicalSystemType, "PowerBalanced", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(canonicalSystemType, "PowerUnBalanced", StringComparison.OrdinalIgnoreCase);
        }

        public static bool Validate(
            IReadOnlyList<CircuitElementInfo> elements,
            string canonicalSystemType,
            CircuitPanelInfo panel,
            out ToolResult error)
        {
            error = null;
            if (elements == null || elements.Count == 0)
            {
                error = ToolResult.Error("INVALID_PARAMS", "Provide at least one element id in 'elementIds'.", "Pass one or more electrical fixture/equipment element ids.");
                return false;
            }

            bool isPower = IsPowerSystemType(canonicalSystemType);
            var perElementErrors = new JArray();

            if (panel != null && isPower && !panel.HasDistributionSystem)
            {
                error = ToolResult.Error(
                    "INVALID_PANEL",
                    $"Panel '{panel.Name}' (id {panel.PanelId}) has no Distribution System assigned.",
                    "Assign a Distribution System to the panel in Revit before connecting power circuits to it.");
                return false;
            }

            double? referenceVoltageV = null;
            long? referenceElementId = null;

            foreach (CircuitElementInfo el in elements)
            {
                IReadOnlyList<ElectricalConnectorInfo> conns = el.Connectors;
                if (conns == null || conns.Count == 0)
                {
                    perElementErrors.Add(BuildElementError(el.ElementId, "NO_ELECTRICAL_CONNECTOR",
                        $"Element {el.ElementId} ('{el.Name}') has no electrical connector."));
                    continue;
                }

                List<ElectricalConnectorInfo> matching = conns.Where(c => ConnectorMatchesSystem(c.SystemType, canonicalSystemType)).ToList();
                if (matching.Count == 0)
                {
                    string found = string.Join(", ", conns.Select(c => c.SystemType).Distinct(StringComparer.OrdinalIgnoreCase));
                    perElementErrors.Add(BuildElementError(el.ElementId, "SYSTEM_TYPE_MISMATCH",
                        $"Element {el.ElementId} ('{el.Name}') has no matching '{canonicalSystemType}' connector (found: {found})."));
                    continue;
                }

                List<ElectricalConnectorInfo> available = matching.Where(c => !c.IsConnected && !c.IsOnCircuit).ToList();
                if (available.Count == 0)
                {
                    perElementErrors.Add(BuildElementError(el.ElementId, "ALREADY_ON_CIRCUIT",
                        $"Element {el.ElementId} ('{el.Name}') is already assigned to an electrical circuit (no open '{canonicalSystemType}' connector)."));
                    continue;
                }

                if (isPower)
                {
                    ElectricalConnectorInfo chosen = available[0];
                    if (chosen.VoltageV.HasValue && chosen.VoltageV.Value > 0.1)
                    {
                        double v = Math.Round(chosen.VoltageV.Value, 1);

                        if (panel != null && panel.AllowedVoltagesV != null && panel.AllowedVoltagesV.Count > 0)
                        {
                            bool fitsPanel = panel.AllowedVoltagesV.Any(pv => VoltagesMatch(v, pv));
                            if (!fitsPanel)
                            {
                                string allowedStr = string.Join(" / ", panel.AllowedVoltagesV.Select(pv => $"{Math.Round(pv, 1)} V"));
                                perElementErrors.Add(BuildElementError(el.ElementId, "VOLTAGE_MISMATCH",
                                    $"Element {el.ElementId} ('{el.Name}') voltage {v} V does not match panel '{panel.Name}' ({panel.DistributionSystemName}: {allowedStr})."));
                                continue;
                            }
                        }

                        if (!referenceVoltageV.HasValue)
                        {
                            referenceVoltageV = v;
                            referenceElementId = el.ElementId;
                        }
                        else if (!VoltagesMatch(v, referenceVoltageV.Value))
                        {
                            perElementErrors.Add(BuildElementError(el.ElementId, "VOLTAGE_MISMATCH",
                                $"Element {el.ElementId} ('{el.Name}') voltage {v} V does not match element {referenceElementId.Value} voltage {referenceVoltageV.Value} V."));
                        }
                    }
                }
            }

            if (perElementErrors.Count > 0)
            {
                string summary = string.Join("; ", perElementErrors.Take(4).Select(e => (string)e["reason"]));
                if (perElementErrors.Count > 4)
                    summary += $" (+{perElementErrors.Count - 4} more)";

                error = ToolResult.Error(
                    "CIRCUIT_VALIDATION_FAILED",
                    $"Cannot create '{canonicalSystemType}' circuit ({perElementErrors.Count} element error(s)): {summary}",
                    "Nothing was changed in the model. Fix the per-element issues listed in data.errors and retry.",
                    new JObject
                    {
                        ["errorCount"] = perElementErrors.Count,
                        ["errors"] = perElementErrors
                    });
                return false;
            }

            return true;
        }

        private static bool ConnectorMatchesSystem(string connectorSystemType, string requestedCanonical)
        {
            if (string.Equals(connectorSystemType, requestedCanonical, StringComparison.OrdinalIgnoreCase))
                return true;

            if (IsPowerSystemType(requestedCanonical) && IsPowerSystemType(connectorSystemType))
                return true;

            return false;
        }

        private static bool VoltagesMatch(double v1, double v2)
        {
            double tol = Math.Max(2.0, Math.Max(Math.Abs(v1), Math.Abs(v2)) * 0.05);
            return Math.Abs(v1 - v2) <= tol;
        }

        private static JObject BuildElementError(long elementId, string code, string reason) => new JObject
        {
            ["elementId"] = elementId,
            ["code"] = code,
            ["reason"] = reason
        };
    }
}
