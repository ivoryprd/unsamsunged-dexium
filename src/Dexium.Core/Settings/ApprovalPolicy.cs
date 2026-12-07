namespace Dexium.Core.Settings;

public enum ApprovalDecision
{
    /// <summary>Accept the phone without asking.</summary>
    Accept,
    /// <summary>Reject the phone without asking.</summary>
    Reject,
    /// <summary>Ask the user on the PC.</summary>
    Ask,
}

/// <summary>Decides what to do when a phone starts a Wireless DeX connection.</summary>
public static class ApprovalPolicy
{
    public static ApprovalDecision Decide(DexiumSettings settings, string? transmitterMac)
    {
        string mac = NormalizeMac(transmitterMac);
        if (mac.Length > 0 && settings.BlockedTransmitters.Contains(mac))
            return ApprovalDecision.Reject;

        return settings.Approval switch
        {
            ConnectionApproval.AllowAll => ApprovalDecision.Accept,
            // With RequirePin the phone already proved it can see the PC's screen.
            ConnectionApproval.RequirePin => ApprovalDecision.Accept,
            ConnectionApproval.AskEveryTime => ApprovalDecision.Ask,
            _ => mac.Length > 0 && settings.TrustedTransmitters.Contains(mac) ? ApprovalDecision.Accept : ApprovalDecision.Ask,
        };
    }

    /// <summary>Normalizes "aa-bb-cc-dd-ee-ff" / "AABBCCDDEEFF" / "aa:bb:..." to "AA:BB:CC:DD:EE:FF".</summary>
    public static string NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return "";
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return mac.Trim().ToUpperInvariant();
        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public static void Remember(DexiumSettings settings, string? transmitterMac, bool allowed)
    {
        string mac = NormalizeMac(transmitterMac);
        if (mac.Length == 0) return;
        if (allowed)
        {
            settings.BlockedTransmitters.Remove(mac);
            settings.TrustedTransmitters.Add(mac);
        }
        else
        {
            settings.TrustedTransmitters.Remove(mac);
            settings.BlockedTransmitters.Add(mac);
        }
    }
}
