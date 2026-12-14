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
