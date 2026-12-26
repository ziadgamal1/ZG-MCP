using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Validates and normalizes MCP tool call arguments against the tool's JSON Schema before any handler runs.
    /// </summary>
    public static class ToolArgumentValidator
    {
        private static readonly (string Alias, string Canonical)[] TopLevelAliases =
        {
            ("dryRun", "dry_run"),
            ("ids", "elementIds")
        };

        public static bool ValidateAndNormalize(
            JObject rawArguments,
            JObject schema,
            out JObject normalizedArguments,
            out ToolResult error)
        {
            normalizedArguments = null;
            error = null;

            JObject input = rawArguments != null ? (JObject)rawArguments.DeepClone() : new JObject();
            if (schema == null)
            {
                normalizedArguments = input;
                return true;
            }

            JObject topProps = schema["properties"] as JObject;
            if (!NormalizeTopLevelAliases(input, topProps, out error))
                return false;

            if (!ValidateObject(input, schema, pathPrefix: string.Empty, isTopLevel: true, out JObject normalized, out error))
                return false;

            normalizedArguments = normalized;
            return true;
        }

        private static bool NormalizeTopLevelAliases(JObject args, JObject schemaProps, out ToolResult error)
        {
            error = null;
            if (schemaProps == null)
                return true;

            foreach (var (alias, canonical) in TopLevelAliases)
            {
                if (schemaProps[canonical] == null)
                    continue;

                bool hasAlias = args.TryGetValue(alias, StringComparison.Ordinal, out JToken aliasVal);
                if (!hasAlias)
                    continue;

                bool hasCanonical = args.TryGetValue(canonical, StringComparison.Ordinal, out JToken canonicalVal);
                bool aliasIsNull = aliasVal == null || aliasVal.Type == JTokenType.Null;
                bool canonicalIsNull = !hasCanonical || canonicalVal == null || canonicalVal.Type == JTokenType.Null;

                // null in either spelling means "not given".
                if (aliasIsNull)
                {
                    args.Remove(alias);
                    continue;
                }

                if (canonicalIsNull)
                {
                    args.Remove(alias);
                    args[canonical] = aliasVal;
                    continue;
                }

                // Both spellings are non-null: validate both first against the schema, then compare exact normalized values.
                if (schemaProps[canonical] is JObject propSchema)
                {
                    if (!ValidateValue(canonicalVal, propSchema, canonical, out JToken normCanonical, out error))
                        return false;
                    if (!ValidateValue(aliasVal, propSchema, alias, out JToken normAlias, out error))
                        return false;

                    if (!AreEquivalentJsonValues(normAlias, normCanonical))
                    {
                        error = ToolResult.Error(
                            "INVALID_PARAMS",
                            $"Conflicting values passed for alias '{alias}' and '{canonical}'.",
                            $"Pass only '{canonical}' (or pass identical values if both are present).");
                        return false;
                    }

                    args.Remove(alias);
                    args[canonical] = normCanonical;
                }
                else
                {
                    if (!AreEquivalentJsonValues(aliasVal, canonicalVal))
                    {
                        error = ToolResult.Error(
                            "INVALID_PARAMS",
                            $"Conflicting values passed for alias '{alias}' and '{canonical}'.",
                            $"Pass only '{canonical}' (or pass identical values if both are present).");
                        return false;
                    }
                    args.Remove(alias);
                }
            }

            return true;
        }

        private static bool ValidateObject(
            JObject obj,
            JObject schema,
            string pathPrefix,
            bool isTopLevel,
            out JObject normalized,
            out ToolResult error)
        {
            normalized = new JObject();
            error = null;

            JObject props = schema["properties"] as JObject;
            var validNames = props != null
                ? props.Properties().Select(p => p.Name).ToList()
                : new List<string>();

            var requiredSet = new HashSet<string>(StringComparer.Ordinal);
            if (schema["required"] is JArray reqArr)
            {
                foreach (JToken r in reqArr)
                {
                    if (r.Type == JTokenType.String)
                        requiredSet.Add((string)r);
                }
            }

            bool disallowUnknown = props != null &&
                (isTopLevel || (schema["additionalProperties"]?.Type == JTokenType.Boolean && !(bool)schema["additionalProperties"]));

            // 1. Check unknown properties first so typos like dryRun/hightMm fail immediately with suggestions.
            if (disallowUnknown)
            {
                foreach (JProperty prop in obj.Properties())
                {
                    if (props[prop.Name] != null)
                        continue;

                    string displayPath = CombinePath(pathPrefix, prop.Name);
                    List<string> closest = ModellingMath.FindClosestNames(prop.Name, validNames, 1);
                    string closestText = closest.Count > 0 ? $" Did you mean '{closest[0]}'?" : string.Empty;
                    string validList = validNames.Count > 0 ? string.Join(", ", validNames) : "(none)";

                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Unknown argument '{displayPath}'.{closestText} Valid arguments: {validList}.",
                        closest.Count > 0
                            ? $"Replace '{prop.Name}' with '{closest[0]}', or use one of: {validList}."
                            : $"Remove '{displayPath}'. Valid arguments: {validList}.");
                    return false;
                }
            }

            // 2. Check required properties (null counts as missing).
            foreach (string reqName in requiredSet)
            {
                if (!obj.TryGetValue(reqName, StringComparison.Ordinal, out JToken reqVal) ||
                    reqVal == null ||
                    reqVal.Type == JTokenType.Null)
                {
                    string displayPath = CombinePath(pathPrefix, reqName);
                    string validList = validNames.Count > 0 ? string.Join(", ", validNames) : "(none)";
                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Missing required argument '{displayPath}'. Valid arguments: {validList}.",
                        $"Provide required argument '{displayPath}' and retry.");
                    return false;
                }
            }

            // 3. Validate each provided property; strip optional nulls.
            foreach (JProperty prop in obj.Properties())
            {
                if (prop.Value == null || prop.Value.Type == JTokenType.Null)
                {
                    // Required nulls were already rejected above; optional null means "not given".
                    continue;
                }

                if (props != null && props[prop.Name] is JObject propSchema)
                {
                    string childPath = CombinePath(pathPrefix, prop.Name);
                    if (!ValidateValue(prop.Value, propSchema, childPath, out JToken normVal, out error))
                        return false;
                    normalized[prop.Name] = normVal;
                }
                else
                {
                    normalized[prop.Name] = prop.Value.DeepClone();
                }
            }

            return true;
        }

        private static bool ValidateValue(
            JToken token,
            JObject schema,
            string path,
            out JToken normalized,
            out ToolResult error)
        {
            normalized = token;
            error = null;

            List<string> allowedTypes = GetAllowedTypes(schema);
            if (allowedTypes.Count > 0)
            {
                if (!TryMatchAndNormalizeType(token, allowedTypes, out JToken typedVal))
                {
                    string expected = string.Join(" or ", allowedTypes);
                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Invalid type for argument '{path}': expected {expected}, got {DescribeTokenType(token)}.",
                        $"Pass a valid {expected} value for '{path}'.");
                    return false;
                }
                normalized = typedVal;
            }

            if (schema["enum"] is JArray enumArr && enumArr.Count > 0)
            {
                bool matched = false;
                var allowedStrings = new List<string>(enumArr.Count);
                foreach (JToken candidate in enumArr)
                {
                    allowedStrings.Add(candidate.Type == JTokenType.String ? (string)candidate : candidate.ToString());
                    if (AreEquivalentJsonValues(normalized, candidate))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    string rawText = normalized.Type == JTokenType.String ? (string)normalized : normalized.ToString();
                    List<string> closest = ModellingMath.FindClosestNames(rawText, allowedStrings, 1);
                    string closestText = closest.Count > 0 ? $" Did you mean '{closest[0]}'?" : string.Empty;
                    string validList = string.Join(", ", allowedStrings);

                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Invalid value '{rawText}' for argument '{path}'.{closestText} Valid values: {validList}.",
                        closest.Count > 0
                            ? $"Use '{closest[0]}' or one of: {validList}."
                            : $"Use one of: {validList}.");
                    return false;
                }
            }

            if (normalized is JObject objVal)
            {
                if (!ValidateObject(objVal, schema, path, isTopLevel: false, out JObject normObj, out error))
                    return false;
                normalized = normObj;
                return true;
            }

            if (normalized is JArray arrVal)
            {
                int? minItems = schema["minItems"]?.Value<int?>();
                int? maxItems = schema["maxItems"]?.Value<int?>();
                if (minItems.HasValue && arrVal.Count < minItems.Value)
                {
                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Argument '{path}' has {arrVal.Count} item(s), but requires at least {minItems.Value}.",
                        $"Provide at least {minItems.Value} item(s) for '{path}'.");
                    return false;
                }
                if (maxItems.HasValue && arrVal.Count > maxItems.Value)
                {
                    error = ToolResult.Error(
                        "INVALID_PARAMS",
                        $"Argument '{path}' has {arrVal.Count} item(s), but allows at most {maxItems.Value}.",
                        $"Provide at most {maxItems.Value} item(s) for '{path}'.");
                    return false;
                }

                if (schema["items"] is JObject itemSchema)
                {
                    var normArr = new JArray();
                    for (int i = 0; i < arrVal.Count; i++)
                    {
                        JToken item = arrVal[i];
                        string itemPath = $"{path}[{i}]";
                        if (item == null || item.Type == JTokenType.Null)
                        {
                            string expected = string.Join(" or ", GetAllowedTypes(itemSchema));
                            error = ToolResult.Error(
                                "INVALID_PARAMS",
                                $"Invalid null item at '{itemPath}': expected {(string.IsNullOrEmpty(expected) ? "non-null value" : expected)}.",
                                $"Replace null at '{itemPath}' with a valid value.");
                            return false;
                        }

                        if (!ValidateValue(item, itemSchema, itemPath, out JToken normItem, out error))
                            return false;
                        normArr.Add(normItem);
                    }
                    normalized = normArr;
                }
            }

            return true;
        }

        private static List<string> GetAllowedTypes(JObject schema)
        {
            var types = new List<string>();
            JToken typeTok = schema["type"];
            if (typeTok == null)
                return types;

            if (typeTok.Type == JTokenType.String)
            {
                types.Add((string)typeTok);
            }
            else if (typeTok is JArray arr)
            {
                foreach (JToken t in arr)
                {
                    if (t.Type == JTokenType.String)
                        types.Add((string)t);
                }
            }

            return types;
        }

        public static bool TryExtractExactInt64(JToken token, out long value)
        {
            value = 0;
            if (token == null) return false;

            if (token.Type == JTokenType.Integer)
            {
                object raw = (token as JValue)?.Value;
                if (raw is long lv)
                {
                    value = lv;
                    return true;
                }
                if (raw is int iv)
                {
                    value = iv;
                    return true;
                }
                if (raw is BigInteger bi)
                {
                    if (bi < long.MinValue || bi > long.MaxValue)
                        return false;
                    value = (long)bi;
                    return true;
                }
                if (raw is ulong ulv)
                {
                    if (ulv > (ulong)long.MaxValue)
                        return false;
                    value = (long)ulv;
                    return true;
                }
                try
                {
                    value = token.Value<long>();
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            if (token.Type == JTokenType.Float)
            {
                object raw = (token as JValue)?.Value;
                if (raw is decimal dec)
                {
                    if (decimal.Truncate(dec) != dec)
                        return false;
                    if (dec < long.MinValue || dec > long.MaxValue)
                        return false;
                    value = (long)dec;
                    return true;
                }

                double d;
                try
                {
                    d = token.Value<double>();
                }
                catch
                {
                    return false;
                }

                // Exact IEEE-754 double bounds for Int64: -2^63 is exact, +2^63 (9223372036854775808.0) overflows long.MaxValue.
                const double MinLongAsDouble = -9223372036854775808.0;
                const double MaxLongExclusiveAsDouble = 9223372036854775808.0;
                if (double.IsNaN(d) || double.IsInfinity(d) || Math.Truncate(d) != d)
                    return false;
                if (d < MinLongAsDouble || d >= MaxLongExclusiveAsDouble)
                    return false;

                value = (long)d;
                return true;
            }

            return false;
        }

        private static bool TryMatchAndNormalizeType(JToken token, List<string> allowedTypes, out JToken normalized)
        {
            normalized = token;

            foreach (string expected in allowedTypes)
            {
                switch (expected)
                {
                    case "string":
                        if (token.Type == JTokenType.String) return true;
                        break;

                    case "boolean":
                        if (token.Type == JTokenType.Boolean) return true;
                        break;

                    case "number":
                        if (token.Type == JTokenType.Integer)
                        {
                            try
                            {
                                double d = token.Value<double>();
                                if (!double.IsNaN(d) && !double.IsInfinity(d))
                                    return true;
                            }
                            catch
                            {
                                return false;
                            }
                        }
                        if (token.Type == JTokenType.Float)
                        {
                            object raw = (token as JValue)?.Value;
                            if (raw is decimal)
                                return true;
                            try
                            {
                                double d = token.Value<double>();
                                if (!double.IsNaN(d) && !double.IsInfinity(d))
                                    return true;
                            }
                            catch
                            {
                                return false;
                            }
                        }
                        break;

                    case "integer":
                        if (TryExtractExactInt64(token, out long exactInt))
                        {
                            normalized = new JValue(exactInt);
                            return true;
                        }
                        break;

                    case "array":
                        if (token.Type == JTokenType.Array) return true;
                        break;

                    case "object":
                        if (token.Type == JTokenType.Object) return true;
                        break;
                }
            }

            return false;
        }

        private static bool AreEquivalentJsonValues(JToken a, JToken b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a.Type == JTokenType.Null && b.Type == JTokenType.Null) return true;

            if ((a.Type == JTokenType.Integer || a.Type == JTokenType.Float) &&
                (b.Type == JTokenType.Integer || b.Type == JTokenType.Float))
            {
                bool aIsInt = TryExtractExactInt64(a, out long ai);
                bool bIsInt = TryExtractExactInt64(b, out long bi);
                if (aIsInt && bIsInt)
                    return ai == bi;
                if (aIsInt || bIsInt)
                    return false;

                if (TryExtractExactDecimal(a, out decimal ad) && TryExtractExactDecimal(b, out decimal bd))
                    return ad == bd;

                try
                {
                    return a.Value<double>().Equals(b.Value<double>());
                }
                catch
                {
                    return JToken.DeepEquals(a, b);
                }
            }

            if (a is JArray arrA && b is JArray arrB)
            {
                if (arrA.Count != arrB.Count) return false;
                for (int i = 0; i < arrA.Count; i++)
                {
                    if (!AreEquivalentJsonValues(arrA[i], arrB[i]))
                        return false;
                }
                return true;
            }

            if (a is JObject objA && b is JObject objB)
            {
                if (objA.Count != objB.Count) return false;
                foreach (JProperty prop in objA.Properties())
                {
                    if (!objB.TryGetValue(prop.Name, StringComparison.Ordinal, out JToken otherVal))
                        return false;
                    if (!AreEquivalentJsonValues(prop.Value, otherVal))
                        return false;
                }
                return true;
            }

            return JToken.DeepEquals(a, b);
        }

        private static bool TryExtractExactDecimal(JToken token, out decimal value)
        {
            value = 0m;
            if (token == null) return false;
            object raw = (token as JValue)?.Value;
            if (raw is decimal dec) { value = dec; return true; }
            if (raw is long lv) { value = lv; return true; }
            if (raw is int iv) { value = iv; return true; }
            if (raw is BigInteger bi)
            {
                if (bi < new BigInteger(decimal.MinValue) || bi > new BigInteger(decimal.MaxValue))
                    return false;
                value = (decimal)bi;
                return true;
            }
            if (raw is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return false;
                try
                {
                    value = Convert.ToDecimal(d);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        private static string DescribeTokenType(JToken token)
        {
            if (token == null) return "null";
            switch (token.Type)
            {
                case JTokenType.Integer: return TryExtractExactInt64(token, out _) ? "integer" : "an integer outside the supported 64-bit range";
                case JTokenType.Float: return "number";
                case JTokenType.String: return "string";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Array: return "array";
                case JTokenType.Object: return "object";
                case JTokenType.Null: return "null";
                default: return token.Type.ToString().ToLowerInvariant();
            }
        }

        private static string CombinePath(string prefix, string name) =>
            string.IsNullOrEmpty(prefix) ? name : $"{prefix}.{name}";
    }
}
