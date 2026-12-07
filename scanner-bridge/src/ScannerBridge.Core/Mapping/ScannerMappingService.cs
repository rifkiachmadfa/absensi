using ScannerBridge.Models;

namespace ScannerBridge.Mapping;

public sealed record MappingStatus(
    DiscoveredDevice Device,
    string? AssignedScannerId,
    string? AssignedName
)
{
    public bool IsAssigned => AssignedScannerId is not null;
}

/// <summary>
/// Mencocokkan device yang terdeteksi saat ini dengan scanner-map.json --
/// tidak pernah menebak atau auto-assign. (Penulisan mapping sekarang lewat
/// <see cref="ConfigStore"/>.)
/// </summary>
public static class ScannerMappingService
{
    public static List<MappingStatus> MatchAgainstConfig(
        IEnumerable<DiscoveredDevice> discovered,
        ScannerMapConfig config)
    {
        var result = new List<MappingStatus>();

        foreach (var device in discovered)
        {
            var match = config.Scanners.FirstOrDefault(s =>
                string.Equals(s.DevicePath, device.DevicePath, StringComparison.OrdinalIgnoreCase));

            result.Add(new MappingStatus(
                Device: device,
                AssignedScannerId: match?.Id,
                AssignedName: match?.Name
            ));
        }

        return result;
    }
}
