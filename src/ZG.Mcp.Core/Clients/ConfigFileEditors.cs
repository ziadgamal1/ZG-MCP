using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core.Clients
{
    public static class JsonConfigEditor
    {
        public static bool TryInspect(string content, string rootKey, string serverName, out bool isConnected, out string error)
        {
            isConnected = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            if (!TryParseRoot(content, out JObject root, out error))
                return false;

            if (!root.TryGetValue(rootKey, out JToken serversToken) || serversToken.Type == JTokenType.Null)
                return true;

            if (!(serversToken is JObject serversObj))
            {
                error = $"Expected '{rootKey}' to be a JSON object.";
                return false;
            }

            isConnected = serversObj[serverName] != null;
            return true;
        }

        public static bool TryMerge(
            string content,
            string rootKey,
            string serverName,
            string shimPath,
            bool includeStdioType,
            out string updated,
            out string error)
        {
            updated = null;
            error = null;

            JObject root;
            if (string.IsNullOrWhiteSpace(content))
            {
                root = new JObject();
            }
            else if (!TryParseRoot(content, out root, out error))
            {
                return false;
            }

            JObject serversObj;
            if (!root.TryGetValue(rootKey, out JToken existing) || existing.Type == JTokenType.Null)
            {
                serversObj = new JObject();
                root[rootKey] = serversObj;
            }
            else if (existing is JObject obj)
            {
                serversObj = obj;
            }
            else
            {
                error = $"Expected '{rootKey}' to be a JSON object.";
                return false;
            }

            var entry = new JObject();
            if (includeStdioType)
            {
                entry["type"] = "stdio";
            }
            entry["command"] = shimPath;

            serversObj[serverName] = entry;
            updated = SerializeIndent2(root);
            return true;
        }

        public static bool TryRemove(
            string content,
            string rootKey,
            string serverName,
            out string updated,
            out bool changed,
            out string error)
        {
            updated = content;
            changed = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            if (!TryParseRoot(content, out JObject root, out error))
                return false;

            if (!root.TryGetValue(rootKey, out JToken existing) || existing.Type == JTokenType.Null)
                return true;

            if (!(existing is JObject serversObj))
            {
                error = $"Expected '{rootKey}' to be a JSON object.";
                return false;
            }

            if (serversObj.Remove(serverName))
            {
                changed = true;
                updated = SerializeIndent2(root);
            }

            return true;
        }

        private static bool TryParseRoot(string content, out JObject root, out string error)
        {
            root = null;
            error = null;
            try
            {
                JToken parsed = SafeJson.ParseToken(content);
                if (!(parsed is JObject obj))
                {
                    error = "JSON root must be an object.";
                    return false;
                }
                root = obj;
                return true;
            }
            catch (JsonException ex)
            {
                error = "Invalid JSON: " + ex.Message;
                return false;
            }
        }

        private static string SerializeIndent2(JObject root)
        {
            var sb = new StringBuilder();
            using (var sw = new StringWriter(sb))
            using (var jw = new JsonTextWriter(sw))
            {
                jw.Formatting = Formatting.Indented;
                jw.Indentation = 2;
                jw.IndentChar = ' ';
                root.WriteTo(jw);
            }
            sb.Append('\n');
            return sb.ToString();
        }
    }

    public static class TomlConfigEditor
    {
        public static bool TryInspect(string content, string serverName, out bool isConnected, out string error)
        {
            isConnected = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            List<string> lines = SplitLines(content);
            if (!ValidateBasicToml(lines, out error))
                return false;

            isConnected = FindServerSectionRange(lines, serverName, out _, out _);
            return true;
        }

        public static bool TryMerge(
            string content,
            string serverName,
            string shimPath,
            out string updated,
            out string error)
        {
            updated = null;
            error = null;

            string newline = DetectNewline(content);
            List<string> lines = string.IsNullOrEmpty(content) ? new List<string>() : SplitLines(content);
            if (!ValidateBasicToml(lines, out error))
                return false;

            string header = $"[mcp_servers.{serverName}]";
            string commandLine = $"command = \"{EscapeTomlBasicString(shimPath)}\"";

            if (FindServerSectionRange(lines, serverName, out int start, out int end))
            {
                // Preserve any trailing blank line after the old section if followed by another section.
                bool hadTrailingBlank = end > start + 1 && string.IsNullOrWhiteSpace(lines[end - 1]);
                lines.RemoveRange(start, end - start);
                var replacement = new List<string> { header, commandLine };
                if (hadTrailingBlank && start < lines.Count)
                    replacement.Add(string.Empty);
                lines.InsertRange(start, replacement);
            }
            else
            {
                while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1]))
                    lines.RemoveAt(lines.Count - 1);

                if (lines.Count > 0)
                    lines.Add(string.Empty);

                lines.Add(header);
                lines.Add(commandLine);
            }

            updated = string.Join(newline, lines) + newline;
            return true;
        }

        public static bool TryRemove(
            string content,
            string serverName,
            out string updated,
            out bool changed,
            out string error)
        {
            updated = content;
            changed = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            string newline = DetectNewline(content);
            List<string> lines = SplitLines(content);
            if (!ValidateBasicToml(lines, out error))
                return false;

            if (!FindServerSectionRange(lines, serverName, out int start, out int end))
                return true;

            lines.RemoveRange(start, end - start);

            // Collapse leading or trailing excess blank lines cleanly.
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1]))
                lines.RemoveAt(lines.Count - 1);

            changed = true;
            updated = lines.Count == 0 ? string.Empty : string.Join(newline, lines) + newline;
            return true;
        }

        public static string EscapeTomlBasicString(string value)
        {
            if (value == null) return string.Empty;
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        private static bool FindServerSectionRange(List<string> lines, string serverName, out int startIndex, out int endIndex)
        {
            startIndex = -1;
            endIndex = -1;
            string plainTarget = $"mcp_servers.{serverName}";
            string quotedTarget = $"mcp_servers.\"{serverName}\"";

            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = StripInlineComment(lines[i]).Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) &&
                    !trimmed.StartsWith("[[", StringComparison.Ordinal) &&
                    trimmed.EndsWith("]", StringComparison.Ordinal))
                {
                    string inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    if (inner.Equals(plainTarget, StringComparison.Ordinal) ||
                        inner.Equals(quotedTarget, StringComparison.Ordinal))
                    {
                        startIndex = i;
                        int j = i + 1;
                        while (j < lines.Count)
                        {
                            string nextTrim = StripInlineComment(lines[j]).Trim();
                            if (nextTrim.StartsWith("[", StringComparison.Ordinal))
                                break;
                            j++;
                        }
                        endIndex = j;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ValidateBasicToml(List<string> lines, out string error)
        {
            error = null;
            bool inMultiDouble = false;
            bool inMultiSingle = false;
            int bracketDepth = 0;

            for (int i = 0; i < lines.Count; i++)
            {
                string raw = lines[i];
                string trimmed = raw.Trim();

                if (inMultiDouble)
                {
                    if (trimmed.Contains("\"\"\"")) inMultiDouble = false;
                    continue;
                }
                if (inMultiSingle)
                {
                    if (trimmed.Contains("'''")) inMultiSingle = false;
                    continue;
                }

                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#", StringComparison.Ordinal))
                    continue;

                if (bracketDepth > 0)
                {
                    UpdateBracketDepth(trimmed, ref bracketDepth);
                    continue;
                }

                if (trimmed.StartsWith("[", StringComparison.Ordinal))
                {
                    string noComment = StripInlineComment(trimmed).Trim();
                    bool isArrayTable = noComment.StartsWith("[[", StringComparison.Ordinal);
                    if (isArrayTable)
                    {
                        if (!noComment.EndsWith("]]", StringComparison.Ordinal) || noComment.Length <= 4)
                        {
                            error = $"Malformed TOML table array header on line {i + 1}.";
                            return false;
                        }
                    }
                    else
                    {
                        if (!noComment.EndsWith("]", StringComparison.Ordinal) || noComment.Length <= 2)
                        {
                            error = $"Malformed TOML section header on line {i + 1}.";
                            return false;
                        }
                    }
                    continue;
                }

                int eq = trimmed.IndexOf('=');
                if (eq <= 0)
                {
                    error = $"Invalid TOML syntax on line {i + 1}: expected key = value or [section].";
                    return false;
                }

                string valPart = trimmed.Substring(eq + 1).Trim();
                if (valPart.StartsWith("\"\"\"", StringComparison.Ordinal))
                {
                    if (CountOccurrences(valPart, "\"\"\"") % 2 != 0)
                        inMultiDouble = true;
                    continue;
                }
                if (valPart.StartsWith("'''", StringComparison.Ordinal))
                {
                    if (CountOccurrences(valPart, "'''") % 2 != 0)
                        inMultiSingle = true;
                    continue;
                }

                if (!HasBalancedQuotes(valPart))
                {
                    error = $"Unclosed string literal in TOML on line {i + 1}.";
                    return false;
                }

                UpdateBracketDepth(valPart, ref bracketDepth);
            }

            if (inMultiDouble || inMultiSingle || bracketDepth != 0)
            {
                error = "Unclosed multiline string or array/table in TOML.";
                return false;
            }

            return true;
        }

        private static bool HasBalancedQuotes(string text)
        {
            bool inDouble = false;
            bool inSingle = false;
            bool escaped = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inDouble)
                {
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c == '"') inDouble = false;
                }
                else if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                }
                else
                {
                    if (c == '#') break;
                    if (c == '"') inDouble = true;
                    else if (c == '\'') inSingle = true;
                }
            }

            return !inDouble && !inSingle;
        }

        private static void UpdateBracketDepth(string text, ref int depth)
        {
            bool inDouble = false;
            bool inSingle = false;
            bool escaped = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inDouble)
                {
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c == '"') inDouble = false;
                }
                else if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                }
                else
                {
                    if (c == '#') break;
                    if (c == '"') inDouble = true;
                    else if (c == '\'') inSingle = true;
                    else if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}') depth--;
                }
            }
        }

        private static string StripInlineComment(string line)
        {
            bool inDouble = false;
            bool inSingle = false;
            bool escaped = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inDouble)
                {
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c == '"') inDouble = false;
                }
                else if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                }
                else
                {
                    if (c == '#') return line.Substring(0, i);
                    if (c == '"') inDouble = true;
                    else if (c == '\'') inSingle = true;
                }
            }
            return line;
        }

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0;
            int idx = 0;
            while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
            {
                count++;
                idx += needle.Length;
            }
            return count;
        }

        private static List<string> SplitLines(string content)
        {
            string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");
            var list = new List<string>(normalized.Split('\n'));
            if (list.Count > 0 && list[list.Count - 1] == string.Empty)
                list.RemoveAt(list.Count - 1);
            return list;
        }

        private static string DetectNewline(string content)
        {
            if (!string.IsNullOrEmpty(content) && content.Contains("\r\n"))
                return "\r\n";
            return "\n";
        }
    }

    public static class YamlConfigEditor
    {
        public static bool TryInspect(string content, string rootKey, string serverName, out bool isConnected, out string error)
        {
            isConnected = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            List<string> lines = SplitLines(content);
            if (!ValidateBasicYaml(lines, rootKey, out error))
                return false;

            if (FindTopLevelSection(lines, rootKey, out int sectionStart, out int sectionEnd, out _))
            {
                isConnected = FindChildBlock(lines, sectionStart, sectionEnd, serverName, out _, out _, out _);
            }

            return true;
        }

        public static bool TryMerge(
            string content,
            string rootKey,
            string serverName,
            string shimPath,
            out string updated,
            out string error)
        {
            updated = null;
            error = null;

            string newline = DetectNewline(content);
            List<string> lines = string.IsNullOrEmpty(content) ? new List<string>() : SplitLines(content);
            if (!ValidateBasicYaml(lines, rootKey, out error))
                return false;

            string escapedCommand = EscapeYamlDoubleQuoted(shimPath);

            if (FindTopLevelSection(lines, rootKey, out int sectionStart, out int sectionEnd, out bool inlineEmptyMap))
            {
                if (inlineEmptyMap)
                {
                    lines[sectionStart] = rootKey + ":";
                }

                if (FindChildBlock(lines, sectionStart, sectionEnd, serverName, out int childStart, out int childEnd, out int childIndent))
                {
                    string indent1 = new string(' ', childIndent);
                    string indent2 = new string(' ', childIndent + 2);
                    lines.RemoveRange(childStart, childEnd - childStart);
                    lines.InsertRange(childStart, new[]
                    {
                        $"{indent1}{serverName}:",
                        $"{indent2}command: \"{escapedCommand}\"",
                        $"{indent2}enabled: true"
                    });
                }
                else
                {
                    int childIndentSize = DetectChildIndent(lines, sectionStart, sectionEnd);
                    string indent1 = new string(' ', childIndentSize);
                    string indent2 = new string(' ', childIndentSize + 2);

                    // Insert before any trailing blank lines at the end of the section.
                    int insertAt = sectionEnd;
                    while (insertAt > sectionStart + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1]))
                        insertAt--;

                    lines.InsertRange(insertAt, new[]
                    {
                        $"{indent1}{serverName}:",
                        $"{indent2}command: \"{escapedCommand}\"",
                        $"{indent2}enabled: true"
                    });
                }
            }
            else
            {
                while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1]))
                    lines.RemoveAt(lines.Count - 1);

                if (lines.Count > 0)
                    lines.Add(string.Empty);

                lines.Add($"{rootKey}:");
                lines.Add($"  {serverName}:");
                lines.Add($"    command: \"{escapedCommand}\"");
                lines.Add("    enabled: true");
            }

            updated = string.Join(newline, lines) + newline;
            return true;
        }

        public static bool TryRemove(
            string content,
            string rootKey,
            string serverName,
            out string updated,
            out bool changed,
            out string error)
        {
            updated = content;
            changed = false;
            error = null;

            if (string.IsNullOrWhiteSpace(content))
                return true;

            string newline = DetectNewline(content);
            List<string> lines = SplitLines(content);
            if (!ValidateBasicYaml(lines, rootKey, out error))
                return false;

            if (!FindTopLevelSection(lines, rootKey, out int sectionStart, out int sectionEnd, out _))
                return true;

            if (!FindChildBlock(lines, sectionStart, sectionEnd, serverName, out int childStart, out int childEnd, out _))
                return true;

            lines.RemoveRange(childStart, childEnd - childStart);
            changed = true;
            updated = lines.Count == 0 ? string.Empty : string.Join(newline, lines) + newline;
            return true;
        }

        public static string EscapeYamlDoubleQuoted(string value)
        {
            if (value == null) return string.Empty;
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"");
        }

        private static bool ValidateBasicYaml(List<string> lines, string rootKey, out string error)
        {
            error = null;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;

                // Tab indentation is forbidden in YAML.
                int lead = 0;
                while (lead < line.Length && (line[lead] == ' ' || line[lead] == '\t'))
                {
                    if (line[lead] == '\t')
                    {
                        error = $"Invalid YAML: tab indentation on line {i + 1}.";
                        return false;
                    }
                    lead++;
                }

                string trimmed = line.Trim();
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                    continue;

                // Top-level mapping lines must contain ':' (or be document markers '---'/'...').
                if (lead == 0 &&
                    !trimmed.Equals("---", StringComparison.Ordinal) &&
                    !trimmed.Equals("...", StringComparison.Ordinal))
                {
                    int colon = trimmed.IndexOf(':');
                    if (colon <= 0)
                    {
                        error = $"Invalid YAML on line {i + 1}: expected top-level 'key: value'.";
                        return false;
                    }

                    string key = trimmed.Substring(0, colon).Trim().Trim('"', '\'');
                    if (key.Equals(rootKey, StringComparison.Ordinal))
                    {
                        string rest = StripYamlComment(trimmed.Substring(colon + 1)).Trim();
                        if (!string.IsNullOrEmpty(rest) &&
                            rest != "{}" &&
                            !rest.Equals("null", StringComparison.OrdinalIgnoreCase) &&
                            rest != "~")
                        {
                            error = $"Invalid YAML: '{rootKey}' must be a mapping, found '{rest}'.";
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        private static bool FindTopLevelSection(
            List<string> lines,
            string rootKey,
            out int startIndex,
            out int endIndex,
            out bool inlineEmptyMap)
        {
            startIndex = -1;
            endIndex = -1;
            inlineEmptyMap = false;

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || line[0] == ' ' || line[0] == '#')
                    continue;

                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string key = line.Substring(0, colon).Trim().Trim('"', '\'');
                if (!key.Equals(rootKey, StringComparison.Ordinal))
                    continue;

                string rest = StripYamlComment(line.Substring(colon + 1)).Trim();
                inlineEmptyMap = rest == "{}" || rest.Equals("null", StringComparison.OrdinalIgnoreCase) || rest == "~";
                startIndex = i;

                int j = i + 1;
                while (j < lines.Count)
                {
                    string next = lines[j];
                    if (next.Length > 0 && next[0] != ' ' && next[0] != '#')
                        break;
                    j++;
                }
                endIndex = j;
                return true;
            }

            return false;
        }

        private static bool FindChildBlock(
            List<string> lines,
            int sectionStart,
            int sectionEnd,
            string childName,
            out int childStart,
            out int childEnd,
            out int childIndent)
        {
            childStart = -1;
            childEnd = -1;
            childIndent = 2;

            int minChildIndent = DetectChildIndent(lines, sectionStart, sectionEnd);

            for (int i = sectionStart + 1; i < sectionEnd; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal))
                    continue;

                int indent = CountLeadingSpaces(line);
                if (indent != minChildIndent)
                    continue;

                int colon = trimmed.IndexOf(':');
                if (colon <= 0) continue;

                string key = trimmed.Substring(0, colon).Trim().Trim('"', '\'');
                if (!key.Equals(childName, StringComparison.Ordinal))
                    continue;

                childStart = i;
                childIndent = indent;

                int j = i + 1;
                while (j < sectionEnd)
                {
                    string next = lines[j];
                    string nextTrim = next.Trim();
                    if (nextTrim.Length == 0 || nextTrim.StartsWith("#", StringComparison.Ordinal))
                    {
                        // Stop before a comment/blank line that introduces a sibling key at <= childIndent.
                        int peek = j;
                        while (peek < sectionEnd && (lines[peek].Trim().Length == 0 || lines[peek].Trim().StartsWith("#", StringComparison.Ordinal)))
                            peek++;
                        if (peek >= sectionEnd || CountLeadingSpaces(lines[peek]) <= childIndent)
                            break;
                        j++;
                        continue;
                    }

                    if (CountLeadingSpaces(next) <= childIndent)
                        break;
                    j++;
                }

                childEnd = j;
                return true;
            }

            return false;
        }

        private static int DetectChildIndent(List<string> lines, int sectionStart, int sectionEnd)
        {
            int min = int.MaxValue;
            for (int i = sectionStart + 1; i < sectionEnd; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal))
                    continue;
                int indent = CountLeadingSpaces(lines[i]);
                if (indent > 0 && indent < min)
                    min = indent;
            }
            return min == int.MaxValue ? 2 : min;
        }

        private static int CountLeadingSpaces(string line)
        {
            int count = 0;
            while (count < line.Length && line[count] == ' ') count++;
            return count;
        }

        private static string StripYamlComment(string text)
        {
            bool inDouble = false;
            bool inSingle = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inDouble)
                {
                    if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                    if (c == '"') inDouble = false;
                }
                else if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                }
                else
                {
                    if (c == '#') return text.Substring(0, i);
                    if (c == '"') inDouble = true;
                    else if (c == '\'') inSingle = true;
                }
            }
            return text;
        }

        private static List<string> SplitLines(string content)
        {
            string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");
            var list = new List<string>(normalized.Split('\n'));
            if (list.Count > 0 && list[list.Count - 1] == string.Empty)
                list.RemoveAt(list.Count - 1);
            return list;
        }

        private static string DetectNewline(string content)
        {
            if (!string.IsNullOrEmpty(content) && content.Contains("\r\n"))
                return "\r\n";
            return "\n";
        }
    }
}
