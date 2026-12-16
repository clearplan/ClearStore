using System.Reflection;

namespace ClearStore.Services
{
    /// <summary>
    /// Build version + commit, stamped at build time (see ClearStore.csproj and .github/workflows/deploy.yml).
    /// Shown in the user menu so bug reports can name the exact build.
    /// </summary>
    public static class AppVersion
    {
        public static string Version { get; }
        public static string Commit { get; }
        public static string Display => string.IsNullOrEmpty(Commit) ? $"v{Version}" : $"v{Version} ({Commit})";

        static AppVersion()
        {
            var info = typeof(AppVersion).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

            // "1.1.42+a1b2c3d4e5..." -> version "1.1.42", commit "a1b2c3d"
            var plus = info.IndexOf('+');
            Version = plus >= 0 ? info[..plus] : info;
            var sha = plus >= 0 ? info[(plus + 1)..] : "";
            Commit = sha.Length > 7 ? sha[..7] : sha;
        }
    }
}
