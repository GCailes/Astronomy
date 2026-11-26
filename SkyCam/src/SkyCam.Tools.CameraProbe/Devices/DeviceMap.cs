namespace SkyCam.Tools.CameraProbe.Devices;

/// <summary>Matches the same physical camera across DirectShow and Media Foundation, whose orders can differ.</summary>
public static class DeviceMap
{
    /// <summary>
    /// The part of a device interface path that identifies the device instance, without the interface class GUID:
    /// <c>\\?\usb#vid_32e4&amp;pid_0317&amp;mi_00#6&amp;37ae7eb1&amp;0&amp;0000#{guid}\global</c> → <c>usb#vid_32e4&amp;pid_0317&amp;mi_00#6&amp;37ae7eb1&amp;0&amp;0000</c>.
    /// </summary>
    public static string? InstanceKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var p = path.Trim();
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        var brace = p.IndexOf("#{", StringComparison.Ordinal);
        if (brace >= 0)
        {
            p = p[..brace];
        }

        return p.ToLowerInvariant();
    }

    /// <summary>Finds the index in <paramref name="candidates"/> of the device matching <paramref name="path"/> (or, failing that, <paramref name="name"/>).</summary>
    public static int? Match(string? path, string? name, IEnumerable<(int Index, string Name, string? Path)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates.ToList();
        var key = InstanceKey(path);
        if (key is not null)
        {
            foreach (var c in list)
            {
                if (InstanceKey(c.Path) == key)
                {
                    return c.Index;
                }
            }
        }

        var byName = list.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count == 1 ? byName[0].Index : null;
    }
}
