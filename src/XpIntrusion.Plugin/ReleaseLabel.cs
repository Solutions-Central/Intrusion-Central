using System.Linq;
using System.Reflection;

namespace XpIntrusion.Plugin
{
    /// <summary>The release as XProtect shows it in its plugin lists: "1.0.0-beta.1" while it is a beta, without the build's commit.</summary>
    internal static class ReleaseLabel
    {
        public static string Of(Assembly assembly)
        {
            string? informational = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                int plus = informational!.IndexOf('+');
                return plus > 0 ? informational.Substring(0, plus) : informational;
            }

            return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }
    }
}
