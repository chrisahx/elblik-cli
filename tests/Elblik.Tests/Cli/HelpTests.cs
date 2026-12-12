using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Elblik.Cli;

namespace Elblik.Tests.Cli;

public sealed class HelpTests
{
    public static TheoryData<string, string> Pages =>
        new()
        {
            { "", "not live monitoring or billing" },
            { "auth", "no browser/OAuth login" },
            { "auth set-token", "redirected stdin" },
            { "auth status", "without network calls" },
            { "auth logout", "does not revoke portal tokens" },
            { "meters", "account relationships" },
            { "meters list", "eligible unlinked meters" },
            { "meters show", "required positional <id>" },
            { "meters link", "explicit authorization" },
            { "meters export", "--format csv" },
            { "consumption", "730-day range limit" },
            { "consumption summary", "not instantaneous peak power" },
            { "consumption compare", "null percent change" },
            { "charges", "not historical bill calculations" },
            { "doctor", "does not verify account authorization" },
        };

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task EveryHelpPageIsUsefulAndSafeOffline(string command, string expected)
    {
        foreach (var json in new[] { false, true })
        {
            var help = Normalize(await Render(command, json));
            Assert.Contains(expected, help, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("USAGE:", help);
            Assert.Contains("EXAMPLES:", help);
            Assert.Contains("--json:", help);
            Assert.Contains("without ANSI or prompts", help);
            Assert.Contains("Help/version return an envelope", help);
            AssertNoEscapeCharacters(help);
            if (command.Length > 0)
                Assert.Contains("DESCRIPTION:", help);
        }
    }

    [Theory]
    [InlineData("consumption summary")]
    [InlineData("consumption compare")]
    public async Task AnalyticsHelpShowsApplicableInheritedOptions(string command)
    {
        var help = Normalize(await Render(command, true));
        var options = help.Split("OPTIONS:")[1].Split("GLOBAL OPTION:")[0];
        foreach (
            var flag in new[]
            {
                "--meter <ID>",
                "--from <DATE>",
                "--to <DATE>",
                "--aggregation <LEVEL>",
            }
        )
            Assert.Contains(flag, options);
        Assert.Contains("Required 18-digit meter ID", options);
        Assert.Contains("Actual, Quarter, Hour, Day, Month, Year", options);
        Assert.Contains("Default: Hour", options);
        Assert.DoesNotContain("--format <FORMAT>", options);
        Assert.DoesNotContain("--output <PATH>", options);
        Assert.Contains("unsupported (no CSV)", help);
        if (command.EndsWith("compare", StringComparison.Ordinal))
        {
            Assert.Contains("--against-from <DATE>", options);
            Assert.Contains("--against-to <DATE>", options);
            Assert.DoesNotContain("--year <YEAR>", options);
            Assert.DoesNotContain("--month <YYYY-MM>", options);
        }
        else
        {
            Assert.Contains("--year <YEAR>", options);
            Assert.Contains("--month <YYYY-MM>", options);
        }
    }

    [Theory]
    [InlineData("meters list", "--all", "does not link")]
    [InlineData("meters show", "<id>", "leading zeroes")]
    [InlineData("meters link", "--yes", "confirmation")]
    [InlineData("meters export", "--output <PATH>", "new file")]
    [InlineData("charges", "--format <FORMAT>", "csv only")]
    [InlineData("consumption", "--month <YYYY-MM>", "Calendar month")]
    public async Task ArgumentsAndOptionsHaveDescriptions(
        string command,
        string flag,
        string description
    )
    {
        var help = Normalize(await Render(command, false));
        Assert.Contains(flag, help);
        Assert.Contains(description, help);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task RenderedExamplesPassArgumentValidationWithFakeHttp(string command, string _)
    {
        var help = Normalize(await Render(command, false));
        var examples = help.Split("EXAMPLES:")[1].Split("OPTIONS:")[0];
        // Positional arguments have their own section between examples and options.
        examples = examples.Split("ARGUMENTS:")[0];
        foreach (
            var example in examples
                .Split("elblik ", StringSplitOptions.RemoveEmptyEntries)
                .Where(value => !string.IsNullOrWhiteSpace(value))
        )
        {
            var args = example.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            // A noninteractive test cannot confirm an interactive link example.
            if (args.Take(2).SequenceEqual(new[] { "meters", "link" }) && !args.Contains("--yes"))
                args.Add("--yes");
            using var temp = new TempDirectory();
            using var handler = new FakeHandler(
                (r, ct) => Task.FromResult(FakeHandler.Json("", HttpStatusCode.Unauthorized))
            );
            using var http = new HttpClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            using var bytes = new MemoryStream();
            using var input = new StringReader("test-refresh-token\n");
            for (var index = 0; index < args.Count; index++)
                if (args[index].EndsWith(".csv", StringComparison.Ordinal))
                    args[index] = Path.Combine(temp.Path, args[index]);
            var setup = args.Take(2).SequenceEqual(new[] { "auth", "set-token" });
            string? Environment(string name) =>
                name switch
                {
                    "ELBLIK_ACCESS_TOKEN" when !setup => "test-access-token",
                    "ELBLIK_ENCRYPTION_KEY" => Convert.ToBase64String(new byte[32]),
                    _ => null,
                };
            var code = await CliApplication.RunAsync(
                args.ToArray(),
                http,
                temp.Path,
                Environment,
                stdout,
                stderr,
                bytes,
                input,
                false,
                new FixedClock(),
                default
            );
            Assert.True(code != 2, $"Invalid example: {example}\n{stdout}\n{stderr}");
        }
    }

    [Fact]
    public async Task JsonCanPrecedeTheCommandForHelp()
    {
        Assert.Contains("--against-from", await Render("--json consumption compare", true));
    }

    private static async Task<string> Render(string command, bool json)
    {
        using var temp = new TempDirectory();
        using var handler = new FakeHandler(
            (r, ct) => throw new InvalidOperationException("Help must not use HTTP.")
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var bytes = new MemoryStream();
        using var input = new UnreadableInput();
        var args = command
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Concat(json ? new[] { "--help", "--json" } : new[] { "--help" })
            .ToArray();
        var code = await CliApplication.RunAsync(
            args,
            http,
            temp.Path,
            _ => null,
            stdout,
            stderr,
            bytes,
            input,
            false,
            new FixedClock(),
            default
        );
        Assert.Equal(0, code);
        Assert.Equal(0, handler.Calls);
        Assert.Empty(stderr.ToString());
        Assert.Equal(0, bytes.Length);
        Assert.False(Directory.Exists(temp.Path));
        if (!json)
            return stdout.ToString();
        using var document = JsonDocument.Parse(stdout.ToString());
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.True(root.GetProperty("complete").GetBoolean());
        var text = root.GetProperty("data").GetProperty("text").GetString()!;
        AssertNoEscapeCharacters(text);
        return text;
    }

    [Theory]
    [InlineData("")]
    [InlineData("en-US")]
    [InlineData("da-DK")]
    public void EscapeCharacterCheckIsCultureIndependent(string culture)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            AssertNoEscapeCharacters("DESCRIPTION:\nPlain help text");
            Assert.Throws<Xunit.Sdk.DoesNotContainException>(() =>
                AssertNoEscapeCharacters("DESCRIPTION:\n\u001b[31mColored help\u001b[0m")
            );
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    // Check code points, not substrings: culture-sensitive collation can treat
    // an isolated ESC control character as an ignorable (empty) string.
    private static void AssertNoEscapeCharacters(string text) =>
        Assert.DoesNotContain('\u001b', text);

    private static string Normalize(string text) =>
        Regex.Replace(Regex.Replace(text, @"\x1B\[[0-?]*[ -/]*[@-~]", ""), @"\s+", " ");

    private sealed class UnreadableInput : TextReader
    {
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Help must not read tokens.");

        public override int Read() => throw new InvalidOperationException("Help must not prompt.");
    }
}
