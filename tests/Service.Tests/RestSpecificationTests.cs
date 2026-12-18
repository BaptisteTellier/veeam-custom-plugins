using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace PluginManager.Service.Tests;

/// <summary>
/// VSPC routes the plugin's API from content/any/any/rest-specification/api.yml. When it can't read the spec, every
/// API call is redirected to VSPC's 500 page while the plugin page itself still loads.
/// </summary>
public class RestSpecificationTests
{
    private static string SpecPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "content", "any", "any", "rest-specification", "api.yml");
            if (File.Exists(path) && File.Exists(Path.Combine(directory.FullName, "PluginManager.nuspec")))
            {
                return path;
            }
        }
        throw new FileNotFoundException("api.yml not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void FlowMappings_HaveNoUnquotedCommasInValues()
    {
        // In "{ description: A, B }" the comma ends the value and "B" becomes a key with no value, which isn't valid
        // OpenAPI. Quote such text: { description: "A, B" }.
        var unquoted = new Regex(@"\{\s*\w+:\s*[^""'\s{\[][^}]*,[^}]*\}");
        var offending = File.ReadAllLines(SpecPath())
            .Select((line, index) => (Line: line, Number: index + 1))
            .Where(l => !l.Line.TrimStart().StartsWith('#') && l.Line.Contains("description:") && unquoted.IsMatch(l.Line))
            .Select(l => $"{l.Number}: {l.Line.Trim()}")
            .ToList();

        Assert.True(offending.Count == 0, "Quote these descriptions:\n" + string.Join("\n", offending));
    }
}
