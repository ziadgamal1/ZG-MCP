using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class ImageAttachment
    {
        public string Base64Data { get; }
        public string MimeType { get; }

        public ImageAttachment(string base64Data, string mimeType = "image/png")
        {
            if (string.IsNullOrWhiteSpace(base64Data))
                throw new ArgumentException("Base64 image data is required.", nameof(base64Data));
            Base64Data = base64Data;
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType;
        }
    }

    public sealed class ToolResult
    {
        public bool IsOk { get; }
        public string Summary { get; }
        public JToken Data { get; }
        public List<string> Warnings { get; }
        public List<ImageAttachment> Images { get; }

        public string Code { get; }
        public string Message { get; }
        public string Fix { get; }

        private ToolResult(
            bool isOk,
            string summary,
            JToken data,
            List<string> warnings,
            List<ImageAttachment> images,
            string code,
            string message,
            string fix)
        {
            IsOk = isOk;
            Summary = summary;
            Data = data;
            Warnings = warnings ?? new List<string>();
            Images = images ?? new List<ImageAttachment>();
            Code = code;
            Message = message;
            Fix = fix;
        }

        public static ToolResult Ok(string summary, object data = null, IEnumerable<string> warnings = null)
        {
            JToken token = data == null
                ? new JObject()
                : (data as JToken ?? JToken.FromObject(data));

            var warnList = warnings != null ? new List<string>(warnings) : new List<string>();
            return new ToolResult(true, summary ?? string.Empty, token, warnList, null, null, null, null);
        }

        public static ToolResult OkWithImage(
            string summary,
            object data,
            string base64Data,
            string mimeType = "image/png",
            IEnumerable<string> warnings = null)
        {
            return OkWithImages(summary, data, new[] { new ImageAttachment(base64Data, mimeType) }, warnings);
        }

        public static ToolResult OkWithImages(
            string summary,
            object data,
            IEnumerable<ImageAttachment> images,
            IEnumerable<string> warnings = null)
        {
            JToken token = data == null
                ? new JObject()
                : (data as JToken ?? JToken.FromObject(data));

            var warnList = warnings != null ? new List<string>(warnings) : new List<string>();
            var imgList = images != null ? new List<ImageAttachment>(images) : new List<ImageAttachment>();
            return new ToolResult(true, summary ?? string.Empty, token, warnList, imgList, null, null, null);
        }

        public static ToolResult Error(string code, string message, string fix = null, object data = null)
        {
            JToken token = data == null
                ? null
                : (data as JToken ?? JToken.FromObject(data));

            return new ToolResult(
                false,
                null,
                token,
                null,
                null,
                string.IsNullOrWhiteSpace(code) ? "TOOL_ERROR" : code,
                message ?? "Tool execution failed.",
                fix ?? string.Empty);
        }

        public JObject ToPayloadObject()
        {
            if (IsOk)
            {
                return new JObject
                {
                    ["ok"] = true,
                    ["summary"] = Summary,
                    ["data"] = Data ?? new JObject(),
                    ["warnings"] = new JArray(Warnings)
                };
            }

            var errObj = new JObject
            {
                ["ok"] = false,
                ["code"] = Code,
                ["message"] = Message,
                ["fix"] = Fix
            };
            if (Data != null)
                errObj["data"] = Data;
            return errObj;
        }

        public JObject ToMcpCallResult(int maxResultBytes = ResultSizer.DefaultMaxBytes)
        {
            JObject payload = ToPayloadObject();
            if (IsOk && maxResultBytes > 0)
            {
                // Cap applies to the JSON text payload; binary image blocks are separate.
                payload = ResultSizer.CapPayload(payload, maxResultBytes);
            }

            string jsonText = payload.ToString(Formatting.None);
            var content = new JArray
            {
                new JObject
                {
                    ["type"] = "text",
                    ["text"] = jsonText
                }
            };

            if (IsOk && Images.Count > 0)
            {
                foreach (ImageAttachment img in Images)
                {
                    content.Add(new JObject
                    {
                        ["type"] = "image",
                        ["data"] = img.Base64Data,
                        ["mimeType"] = img.MimeType
                    });
                }
            }

            return new JObject
            {
                ["content"] = content,
                ["structuredContent"] = payload,
                ["isError"] = !IsOk
            };
        }
    }
}
