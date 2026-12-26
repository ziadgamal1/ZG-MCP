using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class PagedResult<T>
    {
        public List<T> Items { get; set; } = new List<T>();
        public int Total { get; set; }
        public int Returned { get; set; }
        public int Offset { get; set; }
        public int Limit { get; set; }
        public string NextCursor { get; set; }
        public bool HasMore => NextCursor != null;
        public bool TruncatedBySize { get; set; }
    }

    public static class Pagination
    {
        public const int DefaultLimit = 50;
        public const int MaxLimit = 200;

        public static bool TryParseCursor(string cursor, out int offset)
        {
            offset = 0;
            if (string.IsNullOrWhiteSpace(cursor))
                return true;

            string trimmed = cursor.Trim();
            if (int.TryParse(trimmed, out int direct) && direct >= 0)
            {
                offset = direct;
                return true;
            }

            try
            {
                byte[] bytes = Convert.FromBase64String(trimmed);
                string decoded = Encoding.UTF8.GetString(bytes);
                if (decoded.StartsWith("o:", StringComparison.Ordinal) &&
                    int.TryParse(decoded.Substring(2), out int parsed) &&
                    parsed >= 0)
                {
                    offset = parsed;
                    return true;
                }
            }
            catch
            {
                // invalid base64
            }

            return false;
        }

        public static string EncodeCursor(int offset)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("o:" + offset);
            return Convert.ToBase64String(bytes);
        }

        public static PagedResult<T> Paginate<T>(
            IReadOnlyList<T> allItems,
            int offset,
            int limit = DefaultLimit,
            int maxBytes = ResultSizer.DefaultMaxBytes)
        {
            if (allItems == null) throw new ArgumentNullException(nameof(allItems));
            if (offset < 0) offset = 0;
            if (limit <= 0) limit = DefaultLimit;
            if (limit > MaxLimit) limit = MaxLimit;

            var page = new List<T>();
            int total = allItems.Count;
            bool truncatedBySize = false;

            // Leave headroom for envelope metadata (~512 bytes) when fitting items into maxBytes.
            int itemBudget = maxBytes > 1024 ? maxBytes - 512 : Math.Max(256, maxBytes);
            int runningBytes = 2; // "[]"

            int end = Math.Min(total, offset + limit);
            for (int i = offset; i < end; i++)
            {
                T item = allItems[i];
                string serialized = JsonConvert.SerializeObject(item, Formatting.None);
                int itemBytes = Encoding.UTF8.GetByteCount(serialized) + 1; // comma

                if (page.Count > 0 && runningBytes + itemBytes > itemBudget)
                {
                    truncatedBySize = true;
                    break;
                }

                page.Add(item);
                runningBytes += itemBytes;
            }

            int nextOffset = offset + page.Count;
            string nextCursor = nextOffset < total ? EncodeCursor(nextOffset) : null;

            return new PagedResult<T>
            {
                Items = page,
                Total = total,
                Returned = page.Count,
                Offset = offset,
                Limit = limit,
                NextCursor = nextCursor,
                TruncatedBySize = truncatedBySize
            };
        }
    }

    public static class ResultSizer
    {
        public const int DefaultMaxBytes = 16 * 1024;

        public static int GetUtf8ByteCount(JToken token)
        {
            return Encoding.UTF8.GetByteCount(token.ToString(Formatting.None));
        }

        /// <summary>
        /// Ensures a serialized ToolResult payload fits within maxBytes by trimming the largest
        /// arrays inside "data" and adding a warning describing what was truncated.
        /// </summary>
        public static JObject CapPayload(JObject payload, int maxBytes = DefaultMaxBytes)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (maxBytes <= 0 || GetUtf8ByteCount(payload) <= maxBytes)
                return payload;

            var clone = (JObject)payload.DeepClone();
            var warnings = clone["warnings"] as JArray;
            if (warnings == null)
            {
                warnings = new JArray();
                clone["warnings"] = warnings;
            }

            int originalBytes = GetUtf8ByteCount(clone);
            string capWarning = $"Result exceeded {maxBytes} bytes ({originalBytes} bytes) and was truncated. Narrow filters or paginate with cursor.";
            warnings.Add(capWarning);

            if (clone["data"] is JObject dataObj)
            {
                // Preserve get_operation envelope (status, operationId, result.ok, result.code,
                // and prefix of result.message/fix/summary) by shortening only inner detail.
                if (dataObj["operationId"] != null &&
                    dataObj["status"] != null &&
                    dataObj["result"] is JObject innerResult)
                {
                    CapOperationEnvelope(clone, innerResult, originalBytes, maxBytes);
                    return clone;
                }

                // Repeatedly trim the largest JArray inside data until the payload fits.
                while (GetUtf8ByteCount(clone) > maxBytes)
                {
                    JArray largest = FindLargestArray(dataObj);
                    if (largest == null || largest.Count == 0)
                        break;

                    int removeCount = Math.Max(1, largest.Count / 3);
                    for (int i = 0; i < removeCount && largest.Count > 0; i++)
                    {
                        largest.RemoveAt(largest.Count - 1);
                    }
                }
            }

            if (GetUtf8ByteCount(clone) <= maxBytes)
                return clone;

            // Fallback: replace data with a compact truncated notice so JSON stays valid and within cap.
            clone["data"] = new JObject
            {
                ["truncated"] = true,
                ["originalBytes"] = originalBytes,
                ["maxBytes"] = maxBytes
            };
            return clone;
        }

        private static void CapOperationEnvelope(JObject clone, JObject innerResult, int originalBytes, int maxBytes)
        {
            const string suffix = "... [truncated]";

            // 1. Try trimming arrays inside innerResult.data first.
            if (innerResult["data"] is JObject innerDataObj)
            {
                bool trimmedAny = false;
                while (GetUtf8ByteCount(clone) > maxBytes)
                {
                    JArray largest = FindLargestArray(innerDataObj);
                    if (largest == null || largest.Count == 0)
                        break;

                    trimmedAny = true;
                    int removeCount = Math.Max(1, largest.Count / 3);
                    for (int i = 0; i < removeCount && largest.Count > 0; i++)
                    {
                        largest.RemoveAt(largest.Count - 1);
                    }
                }

                if (trimmedAny)
                    innerResult["truncated"] = true;
            }

            if (GetUtf8ByteCount(clone) <= maxBytes)
                return;

            // 2. Compact innerResult.data if still over budget.
            if (innerResult["data"] != null)
            {
                int innerDataBytes = GetUtf8ByteCount(innerResult["data"]);
                innerResult["data"] = new JObject
                {
                    ["truncated"] = true,
                    ["originalBytes"] = innerDataBytes
                };
                innerResult["truncated"] = true;
            }

            if (GetUtf8ByteCount(clone) <= maxBytes)
                return;

            // 3. Compact innerResult.warnings if present and non-empty.
            if (innerResult["warnings"] is JArray innerWarnings && innerWarnings.Count > 0)
            {
                int count = innerWarnings.Count;
                innerResult["warnings"] = new JArray($"[{count} warning(s) truncated]");
                innerResult["truncated"] = true;
            }

            if (GetUtf8ByteCount(clone) <= maxBytes)
                return;

            // 4. Shorten inner text fields (message, fix, summary) while keeping leading prefixes
            //    and never dropping operationId, status, ok, or code.
            innerResult["truncated"] = true;
            string[] textKeys = { "message", "fix", "summary" };
            var presentKeys = new List<string>();
            var originalStrings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in textKeys)
            {
                if (innerResult[key]?.Type == JTokenType.String)
                {
                    string val = (string)innerResult[key] ?? string.Empty;
                    presentKeys.Add(key);
                    originalStrings[key] = val;
                    innerResult[key] = string.Empty;
                }
            }

            int baseBytes = GetUtf8ByteCount(clone);
            int remainingBudget = Math.Max(0, maxBytes - baseBytes);

            if (presentKeys.Count > 0 && remainingBudget > 0)
            {
                // Allocate budget fairly: short strings keep their full text, long strings share the rest.
                var allocated = new Dictionary<string, int>(StringComparer.Ordinal);
                var remainingKeys = new List<string>(presentKeys);
                int pool = remainingBudget;

                while (remainingKeys.Count > 0)
                {
                    int share = pool / remainingKeys.Count;
                    bool shrunk = false;
                    for (int i = remainingKeys.Count - 1; i >= 0; i--)
                    {
                        string k = remainingKeys[i];
                        int needed = Encoding.UTF8.GetByteCount(JsonConvert.ToString(originalStrings[k])) - 2;
                        if (needed <= share)
                        {
                            allocated[k] = needed;
                            pool -= needed;
                            remainingKeys.RemoveAt(i);
                            shrunk = true;
                        }
                    }

                    if (!shrunk)
                    {
                        int perKey = Math.Max(0, pool / remainingKeys.Count);
                        foreach (string k in remainingKeys)
                            allocated[k] = perKey;
                        break;
                    }
                }

                foreach (string k in presentKeys)
                {
                    string orig = originalStrings[k];
                    int budget = allocated.TryGetValue(k, out int b) ? b : 0;
                    innerResult[k] = TruncateJsonStringToByteBudget(orig, budget, suffix);
                }

                // Final safety trim in case JSON escaping pushed slightly over maxBytes.
                while (GetUtf8ByteCount(clone) > maxBytes)
                {
                    string longestKey = null;
                    int longestLen = 0;
                    foreach (string k in presentKeys)
                    {
                        string cur = (string)innerResult[k] ?? string.Empty;
                        if (cur.Length > longestLen)
                        {
                            longestLen = cur.Length;
                            longestKey = k;
                        }
                    }

                    if (longestKey == null || longestLen <= suffix.Length + 1)
                        break;

                    int targetLen = Math.Max(suffix.Length + 1, longestLen - Math.Max(16, longestLen / 4));
                    innerResult[longestKey] = TruncateCharsWithSuffix(originalStrings[longestKey], targetLen, suffix);
                }
            }

            if (GetUtf8ByteCount(clone) > maxBytes && innerResult["data"] != null)
            {
                innerResult.Remove("data");
                innerResult["originalBytes"] = originalBytes;
            }
        }

        private static string TruncateJsonStringToByteBudget(string value, int maxJsonContentBytes, string suffix)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            int fullBytes = Encoding.UTF8.GetByteCount(JsonConvert.ToString(value)) - 2;
            if (fullBytes <= maxJsonContentBytes)
                return value;

            if (maxJsonContentBytes <= 0)
                return string.Empty;

            int suffixBytes = Encoding.UTF8.GetByteCount(JsonConvert.ToString(suffix)) - 2;
            if (maxJsonContentBytes <= suffixBytes)
                return TruncateUtf8Chars(value, maxJsonContentBytes);

            int prefixBudget = maxJsonContentBytes - suffixBytes;
            // Binary search character count whose JSON-escaped UTF-8 length fits prefixBudget.
            int lo = 0;
            int hi = value.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                int adjusted = AdjustSurrogateBoundary(value, mid);
                if (adjusted <= lo)
                    break;
                int bytes = Encoding.UTF8.GetByteCount(JsonConvert.ToString(value.Substring(0, adjusted))) - 2;
                if (bytes <= prefixBudget)
                    lo = adjusted;
                else
                    hi = adjusted - 1;
            }

            return value.Substring(0, lo) + suffix;
        }

        private static string TruncateCharsWithSuffix(string value, int maxChars, string suffix)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxChars)
                return value ?? string.Empty;
            int prefixLen = Math.Max(0, maxChars - suffix.Length);
            prefixLen = AdjustSurrogateBoundary(value, prefixLen);
            return value.Substring(0, prefixLen) + suffix;
        }

        private static string TruncateUtf8Chars(string value, int maxBytes)
        {
            int lo = 0;
            int hi = value.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                int adjusted = AdjustSurrogateBoundary(value, mid);
                if (adjusted <= lo)
                    break;
                int bytes = Encoding.UTF8.GetByteCount(JsonConvert.ToString(value.Substring(0, adjusted))) - 2;
                if (bytes <= maxBytes)
                    lo = adjusted;
                else
                    hi = adjusted - 1;
            }
            return value.Substring(0, lo);
        }

        private static int AdjustSurrogateBoundary(string value, int length)
        {
            if (length > 0 && length < value.Length && char.IsHighSurrogate(value[length - 1]))
                return length - 1;
            return length;
        }

        private static JArray FindLargestArray(JObject root)
        {
            JArray largest = null;
            int largestBytes = 0;
            foreach (JProperty prop in root.Properties())
            {
                if (prop.Value is JArray arr && arr.Count > 0)
                {
                    int bytes = GetUtf8ByteCount(arr);
                    if (bytes > largestBytes)
                    {
                        largest = arr;
                        largestBytes = bytes;
                    }
                }
            }
            return largest;
        }
    }
}
