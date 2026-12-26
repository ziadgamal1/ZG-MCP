using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using ZG.Mcp.Core;

namespace ZG.Mcp.Revit.Settings
{
    public sealed class UserSettings
    {
        [JsonProperty("autoStart")]
        public bool AutoStart { get; set; }

        [JsonProperty("familyFolders")]
        public List<string> FamilyFolders { get; set; } = new List<string>();

        public static string GetFilePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "ZG-MCP", "settings.json");
        }

        public static UserSettings Load()
        {
            try
            {
                string path = GetFilePath();
                if (!File.Exists(path))
                    return new UserSettings();

                string json = File.ReadAllText(path, Encoding.UTF8);
                var loaded = SafeJson.DeserializeObject<UserSettings>(json) ?? new UserSettings();
                if (loaded.FamilyFolders == null) loaded.FamilyFolders = new List<string>();
                return loaded;
            }
            catch
            {
                return new UserSettings();
            }
        }

        public void Save()
        {
            try
            {
                string path = GetFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonConvert.SerializeObject(this, Formatting.Indented);
                File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Best-effort settings save.
            }
        }
    }
}
