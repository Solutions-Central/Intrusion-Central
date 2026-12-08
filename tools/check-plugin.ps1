# Loads the staged plugin against the XProtect assemblies installed in one client folder and compiles every
# method, the way the client would as it runs them. A call to something that folder's XProtect does not have
# shows up here instead of in the Smart Client. Nothing is started: no XProtect code runs.
#
#   -XProtectFolder  the XProtect program to check against (Smart Client, Management Client or Event Server folder)
#   -Plugin          the plugin folder to check; the staged build when left out
param(
    [string]$XProtectFolder = 'C:\Program Files\Milestone\XProtect Smart Client',
    [string]$Plugin
)

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

public static class PluginCheck
{
    public static string[] Folders = new string[0];

    public static void Install()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            if (name.EndsWith(".resources")) return null;
            foreach (string folder in Folders)
            {
                string path = Path.Combine(folder, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }

            return null;
        };
    }

    public static List<string> Run(string pluginDll)
    {
        var problems = new List<string>();
        Assembly asm = Assembly.LoadFrom(pluginDll);
        Type[] types;
        try
        {
            types = asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (Exception inner in ex.LoaderExceptions) problems.Add("type load: " + inner.Message);
            return problems;
        }

        int methods = 0;
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (Type type in types)
        {
            if (type.ContainsGenericParameters) continue;
            var members = new List<MethodBase>();
            members.AddRange(type.GetMethods(all));
            members.AddRange(type.GetConstructors(all));
            foreach (MethodBase method in members)
            {
                if (method.IsAbstract || method.ContainsGenericParameters) continue;
                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    methods++;
                }
                catch (Exception ex)
                {
                    problems.Add(type.Name + "." + method.Name + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        problems.Insert(0, "types " + types.Length + ", methods compiled " + methods);
        return problems;
    }
}
'@

$stage = if ($Plugin) { $Plugin } else { Join-Path (Split-Path $PSScriptRoot) 'artifacts\plugin\XpIntrusion' }
[PluginCheck]::Folders = @($stage, $XProtectFolder)
[PluginCheck]::Install()
$platform = Join-Path $XProtectFolder 'VideoOS.Platform.dll'
"against: $XProtectFolder  (VideoOS.Platform " + [Diagnostics.FileVersionInfo]::GetVersionInfo($platform).FileVersion + ')'
$result = [PluginCheck]::Run((Join-Path $stage 'XpIntrusion.Plugin.dll'))
$result | ForEach-Object { '  ' + $_ }
if ($result.Count -eq 1) { '  no problems' }

