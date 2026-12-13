using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Eolent.Parties.Api;

namespace Eolent.Parties.Tests;

/// <summary>The module's messages: Czech has every key English has, with the same placeholders.</summary>
public sealed partial class MessagesTests
{
    private static Dictionary<string, string> Read(string culture)
    {
        using var stream = typeof(PartiesModule).Assembly.GetManifestResourceStream($"i18n/{culture}.json") ?? throw new InvalidOperationException($"i18n/{culture}.json is not embedded.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }

    [GeneratedRegex(@"\{[A-Za-z]+\}")]
    private static partial Regex Placeholder();

    private static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(static m => m.Value).Order(StringComparer.Ordinal)];

    [Fact]
    public void Czech_has_every_key_of_English_with_the_same_placeholders_and_no_other()
    {
        var en = Read("en");
        var cs = Read("cs");
        Assert.Equal([.. en.Keys.Order(StringComparer.Ordinal)], [.. cs.Keys.Order(StringComparer.Ordinal)]);
        foreach (var (key, text) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(cs[key]), key);
            Assert.True(Placeholders(text).SequenceEqual(Placeholders(cs[key])), $"{key}: the placeholders differ.");
        }
    }
}
