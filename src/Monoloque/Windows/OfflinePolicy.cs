using System.Reflection;
using System.Runtime.InteropServices;
using Monoloque.Core;

namespace Monoloque.Windows;

internal static class OfflinePolicy
{
    // NET_FW_PROFILE2_DOMAIN, PRIVATE and PUBLIC. Check all three so changing Wi-Fi
    // networks does not silently switch the application onto an unprotected profile.
    private static readonly int[] Profiles = [1, 2, 4];

    public static void RequireProtection(string? program = null)
    {
        if (!IsProtected(program))
            throw new InvalidOperationException(T.Get("FirewallRequired"));
    }

    internal static bool IsProtected(string? program = null)
    {
        try
        {
            return (program ?? Environment.ProcessPath) is { } executable && HasOutboundBlock(executable);
        }
        catch (Exception error) when (error is COMException or TargetInvocationException or
            UnauthorizedAccessException or MissingMemberException or InvalidCastException)
        {
            return false;
        }
    }

    private static bool HasOutboundBlock(string executable)
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
        var policy = Activator.CreateInstance(type)!;
        object? rules = null;
        object? rule = null;
        try
        {
            const int groupPolicyOverridesLocalRules = 1;
            if (Get(policy, "LocalPolicyModifyState") is null or groupPolicyOverridesLocalRules)
                return false;
            foreach (var profile in Profiles)
            {
                if (Get(policy, "FirewallEnabled", profile) is not true ||
                    Get(policy, "ExcludedInterfaces", profile) is Array { Length: > 0 })
                    return false;
            }

            rules = Get(policy, "Rules")!;
            rule = rules.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, rules,
                [$"Monoloque Offline ({executable})"]);
            const int anyProtocol = 256, outbound = 2, block = 0, allProfiles = 7;
            return rule is not null
                && Get(rule, "Enabled") is true
                && Get(rule, "Action") is block && Get(rule, "Direction") is outbound
                && Get(rule, "Profiles") is int profiles && (profiles & allProfiles) == allProfiles
                && Get(rule, "Protocol") is anyProtocol
                && Get(rule, "LocalAddresses") is "*" && Get(rule, "RemoteAddresses") is "*"
                && Get(rule, "Interfaces") is not Array { Length: > 0 }
                && string.Equals(Get(rule, "InterfaceTypes") as string, "All", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(Get(rule, "ServiceName") as string)
                && string.Equals(Get(rule, "ApplicationName") as string, executable, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (rule is not null) Marshal.ReleaseComObject(rule);
            if (rules is not null) Marshal.ReleaseComObject(rules);
            Marshal.ReleaseComObject(policy);
        }
    }

    private static object? Get(object target, string property, params object[] index) =>
        target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, index);
}
