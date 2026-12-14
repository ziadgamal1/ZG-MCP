using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace ZG.Mcp.Core
{
    public static class Iso19650StandardsLoader
    {
        private const string ResourceName = "ZG.Mcp.Core.standards.iso19650.json";

        public static string GetUserOverridePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "ZG-MCP", "standards", "iso19650.json");
        }

        public static string LoadJson(string explicitFilePath = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitFilePath) && File.Exists(explicitFilePath))
                return File.ReadAllText(explicitFilePath, Encoding.UTF8);

            string userPath = GetUserOverridePath();
            if (File.Exists(userPath))
                return File.ReadAllText(userPath, Encoding.UTF8);

            Assembly asm = typeof(Iso19650StandardsLoader).Assembly;
            using (Stream stream = asm.GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }
    }
}
