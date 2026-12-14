using System;

namespace ZG.Mcp.Core
{
    public enum PermissionProfile
    {
        ReadOnly = 0,
        Document = 1,
        Model = 2,
        Full = 3
    }

    public static class PermissionProfiles
    {
        public static bool IsAllowed(PermissionProfile current, PermissionProfile required)
        {
            return current >= required;
        }

        public static string ToDisplayName(PermissionProfile profile)
        {
            switch (profile)
            {
                case PermissionProfile.ReadOnly: return "Read Only";
                case PermissionProfile.Document: return "Document";
                case PermissionProfile.Model: return "Model";
                case PermissionProfile.Full: return "Full";
                default: return profile.ToString();
            }
        }

        public static bool TryParse(string text, out PermissionProfile profile)
        {
            profile = PermissionProfile.ReadOnly;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string normalized = text.Trim().Replace(" ", "").Replace("_", "").Replace("-", "");
            if (normalized.Equals("readonly", StringComparison.OrdinalIgnoreCase))
            {
                profile = PermissionProfile.ReadOnly;
                return true;
            }
            if (normalized.Equals("document", StringComparison.OrdinalIgnoreCase))
            {
                profile = PermissionProfile.Document;
                return true;
            }
            if (normalized.Equals("model", StringComparison.OrdinalIgnoreCase))
            {
                profile = PermissionProfile.Model;
                return true;
            }
            if (normalized.Equals("full", StringComparison.OrdinalIgnoreCase))
            {
                profile = PermissionProfile.Full;
                return true;
            }
            return false;
        }
    }
}
