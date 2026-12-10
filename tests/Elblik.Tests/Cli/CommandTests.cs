using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Elblik.Cli;
using Elblik.Cli.Commands;
using Elblik.Cli.Output;
using Elblik.Cli.Storage;

namespace Elblik.Tests.Cli;

public sealed class CommandTests
{
    private static async Task<(int Code, JsonElement Json, int Calls)> Run(
        string[] args,
        string response = """{"result":[]}""",
        HttpStatusCode status = HttpStatusCode.OK
    )
    {
        using var temp = new TempDirectory();
        using var handler = new FakeHandler(
            (r, ct) => Task.FromResult(FakeHandler.Json(response, status))
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var bytes = new MemoryStream();
        var code = await CliApplication.RunAsync(
            args,
            http,
            temp.Path,
            name => name == "ELBLIK_ACCESS_TOKEN" ? "stateless" : null,
            stdout,
            stderr,
            bytes,
            new StringReader(""),
            false,
            new FixedClock(),
            default
        );
        Assert.Equal("", stderr.ToString());
        Assert.DoesNotContain("stateless", stdout.ToString());
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        return (code, doc.RootElement.Clone(), handler.Calls);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    public async Task JsonHelpAndVersionAreSingleEnvelopes(string option)
    {
        var result = await Run([option, "--json"]);
        Assert.Equal(0, result.Code);
        Assert.True(result.Json.GetProperty("complete").GetBoolean());
        Assert.NotEmpty(result.Json.GetProperty("data").GetProperty("text").GetString()!);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("missing-command")]
    [InlineData("meters", "show")]
    [InlineData("meters", "show", "123")]
    [InlineData(
        "consumption",
        "--meter",
        "000000000000000001",
        "--year",
        "2025",
        "--from",
        "2025-01-01"
    )]
    [InlineData("consumption", "--from", "2025-01-01", "--to", "2025-02-01")]
    [InlineData(
        "consumption",
        "--meter",
        "000000000000000001",
        "--year",
        "2025",
        "--format",
        "csv"
    )]
    [InlineData("charges", "--meter", "000000000000000001", "--output", "file.csv")]
    [InlineData("meters", "link", "000000000000000001")]
    public async Task InvalidInputNeverMakesNetworkRequests(params string[] args)
    {
        var result = await Run([.. args, "--json"]);
        Assert.Equal(2, result.Code);
        Assert.Equal(
            "invalid_arguments",
            result.Json.GetProperty("errors")[0].GetProperty("code").GetString()
        );
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task CompareAcceptsFlagsAfterSubcommandAndValidatesBothRangesFirst()
    {
        var result = await Run(
            [
                "consumption",
                "compare",
                "--meter",
                "000000000000000001",
                "--from",
                "2025-01-01",
                "--to",
                "2025-02-01",
                "--against-from",
                "2024-01-01",
                "--against-to",
                "2024-02-01",
                "--json",
            ],
            """{"result":[{"id":"000000000000000001","success":false,"errorCode":30015}]}"""
        );
        Assert.Equal(4, result.Code);
        Assert.Equal(2, result.Calls);
        Assert.False(result.Json.GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task RepeatedMeterOptionsRemainSeparateAndFailuresRemainVisible()
    {
        var result = await Run(
            [
                "consumption",
                "--meter",
                "000000000000000001",
                "--meter",
                "000000000000000002",
                "--month",
                "2025-02",
                "--json",
            ],
            """{"result":[{"id":"000000000000000001","success":false,"errorCode":30015},{"id":"000000000000000002","success":false,"errorCode":20010}]}"""
        );
        Assert.Equal(4, result.Code);
        Assert.Equal(2, result.Json.GetProperty("data").GetProperty("meters").GetArrayLength());
        Assert.False(result.Json.GetProperty("complete").GetBoolean());
        Assert.Equal(
            30015,
            result
                .Json.GetProperty("data")
                .GetProperty("windows")[0]
                .GetProperty("results")[0]
                .GetProperty("errorCode")
                .GetInt32()
        );
    }

    [Fact]
    public async Task AuthenticationFailuresAreStructuredAndRedacted()
    {
        var result = await Run(
            ["meters", "list", "--json"],
            "sensitive body",
            HttpStatusCode.Unauthorized
        );
        Assert.Equal(3, result.Code);
        Assert.DoesNotContain("sensitive", result.Json.ToString());
    }

    [Fact]
    public void LeapYearAndMonthShortcutsResolveCalendarBoundaries()
    {
        var year = new RangeSettings { Year = 2024 }.Dates();
        Assert.Equal(366, year.To.DayNumber - year.From.DayNumber);
        var month = new RangeSettings { Month = "2024-02" }.Dates();
        Assert.Equal(29, month.To.DayNumber - month.From.DayNumber);
        Assert.Throws<ArgumentException>(() =>
            new RangeSettings { Month = "2025-02", To = "2025-03-01" }.Dates()
        );
    }

    [Fact]
    public async Task CsvStdoutContainsOnlyOfficialBytes()
    {
        using var temp = new TempDirectory();
        using var handler = new FakeHandler(
            (r, ct) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("official;csv\\r\\n", Encoding.UTF8, "text/csv"),
                };
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var bytes = new MemoryStream();
        var code = await CliApplication.RunAsync(
            ["charges", "--meter", "000000000000000001", "--format", "csv"],
            http,
            temp.Path,
            name => name == "ELBLIK_ACCESS_TOKEN" ? "stateless" : null,
            stdout,
            stderr,
            bytes,
            new StringReader(""),
            false,
            new FixedClock(),
            default
        );
        Assert.Equal(0, code);
        Assert.Equal("", stdout.ToString());
        Assert.Equal("", stderr.ToString());
        Assert.Equal("official;csv\\r\\n", Encoding.UTF8.GetString(bytes.ToArray()));
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public async Task PrivateFileCreationRefusesExistingFiles()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Path);
        var path = Path.Combine(temp.Path, "existing.csv");
        await File.WriteAllTextAsync(path, "original");

        Assert.Throws<IOException>(() =>
        {
            using var stream = PrivateFiles.CreateNew(path);
        });

        Assert.Equal("original", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task SafeFileExportRefusesExistingTargetsAndLeavesNoPartialFile()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Path);
        var target = Path.Combine(temp.Path, "export.csv");
        await SafeExport.WriteAsync(target, "old"u8.ToArray(), default);
        await Assert.ThrowsAsync<IOException>(() =>
            SafeExport.WriteAsync(target, "new"u8.ToArray(), default)
        );
        Assert.Equal("old", await File.ReadAllTextAsync(target));
        using var ct = new CancellationTokenSource();
        ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SafeExport.WriteAsync(
                Path.Combine(temp.Path, "cancelled.csv"),
                new byte[10000],
                ct.Token
            )
        );
        Assert.Single(Directory.GetFiles(temp.Path));
        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(target).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rule = Assert.Single(
                security
                    .GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>()
            );
            using var identity = WindowsIdentity.GetCurrent();
            Assert.Equal(identity.User, rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        }
        else
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(target)
            );
    }
}
