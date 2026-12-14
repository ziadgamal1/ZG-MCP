using System.Reflection;

namespace ZG.Mcp.Core
{
    public static class ZgMcpVersionInfo
    {
        public static string Current { get; } = ResolveVersion();

        private static string ResolveVersion()
        {
            Assembly asm = typeof(ZgMcpVersionInfo).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                return info.InformationalVersion;

            var ver = asm.GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.1.0";
        }
    }
}
