using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using Vdm.Core;

namespace Vdm.App;

/// <summary>The one Windows Firewall rule that lets the phone reach this program. Adding it needs an administrator.</summary>
internal static class FirewallRule
{
    public static string Name => "Saathi phone link" + (AppInfo.TestDir == null ? "" : " (test)");

    /// <summary>Exists: a rule with our name. Allows: it is on and is for this very program.</summary>
    private static (bool Exists, bool Allows) Read()
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
            dynamic rule = policy.Rules.Item(Name); // throws when there is none
            bool allows = (bool)rule.Enabled && (int)rule.Action == 1 &&
                          string.Equals((string)rule.ApplicationName, WindowsIntegration.ExePath, StringComparison.OrdinalIgnoreCase);
            return (true, allows);
        }
        catch (Exception) { return (false, false); }
    }

    public static bool IsAllowed() => Read().Allows;

    /// <summary>Asks for administrator rights and adds the rule. False when that was refused or didn't work.</summary>
    public static async Task<bool> AllowAsync()
    {
        var program = $"program=\"{WindowsIntegration.ExePath}\" action=allow enable=yes protocol=TCP localport={PhoneLink.Port} remoteip=localsubnet";
        var args = Read().Exists
            ? $"advfirewall firewall set rule name=\"{Name}\" new {program}"
            : $"advfirewall firewall add rule name=\"{Name}\" dir=in {program}";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p != null) await p.WaitForExitAsync();
        }
        catch (Win32Exception) { return false; } // the person said no
        return IsAllowed();
    }
}
