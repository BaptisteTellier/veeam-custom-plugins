using System;
using System.Collections.Generic;
using System.Linq;

namespace PluginManager.Service.Catalog;

/// <summary>
/// Orders NuGet-style versions (1.2.3, 1.2.3.4, 1.2.3-beta.1). Missing numeric parts count as 0, a prerelease sorts
/// before its release, and build metadata (+abc) is ignored, as NuGet does.
/// </summary>
public sealed class PluginVersion : IComparable<PluginVersion>
{
    private readonly long[] _numbers;
    private readonly string[] _prerelease;

    private PluginVersion(long[] numbers, string[] prerelease)
    {
        _numbers = numbers;
        _prerelease = prerelease;
    }

    public bool IsPrerelease => _prerelease.Length > 0;

    public static bool TryParse(string? text, out PluginVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }
        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            value = value[..plus];
        }

        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        var pre = dash >= 0 ? value[(dash + 1)..] : string.Empty;

        var parts = core.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }
        var numbers = new long[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !parts[i].All(char.IsAsciiDigit) || !long.TryParse(parts[i], out numbers[i]))
            {
                return false;
            }
        }

        if (dash >= 0 && pre.Length == 0)
        {
            return false;
        }

        version = new PluginVersion(numbers, pre.Length == 0 ? Array.Empty<string>() : pre.Split('.'));
        return true;
    }

    /// <summary>Compares two version strings; text that isn't a version sorts first, by ordinal comparison.</summary>
    public static int Compare(string? left, string? right)
    {
        var leftOk = TryParse(left, out var l);
        var rightOk = TryParse(right, out var r);
        return (leftOk, rightOk) switch
        {
            (true, true) => l.CompareTo(r),
            (true, false) => 1,
            (false, true) => -1,
            _ => string.CompareOrdinal(left, right),
        };
    }

    public static bool AreEqual(string? left, string? right) => Compare(left, right) == 0;

    public int CompareTo(PluginVersion? other)
    {
        if (other == null)
        {
            return 1;
        }
        for (var i = 0; i < 4; i++)
        {
            var c = _numbers[i].CompareTo(other._numbers[i]);
            if (c != 0)
            {
                return c;
            }
        }

        if (!IsPrerelease || !other.IsPrerelease)
        {
            return other.IsPrerelease.CompareTo(IsPrerelease);
        }

        for (var i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
        {
            var c = ComparePrereleaseLabel(_prerelease[i], other._prerelease[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    // SemVer 2.0: numeric labels compare as numbers and sort before alphanumeric ones; NuGet ignores case.
    private static int ComparePrereleaseLabel(string a, string b)
    {
        var aNumeric = long.TryParse(a, out var an) && a.All(char.IsAsciiDigit);
        var bNumeric = long.TryParse(b, out var bn) && b.All(char.IsAsciiDigit);
        return (aNumeric, bNumeric) switch
        {
            (true, true) => an.CompareTo(bn),
            (true, false) => -1,
            (false, true) => 1,
            _ => string.Compare(a, b, StringComparison.OrdinalIgnoreCase),
        };
    }

    public static IEnumerable<T> Descending<T>(IEnumerable<T> items, Func<T, string> version) =>
        items.OrderByDescending(version, Comparer<string>.Create(Compare));
}
