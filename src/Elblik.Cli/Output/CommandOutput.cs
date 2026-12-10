using System.Net;
using System.Text.Json;
using Elblik.Cli.Auth;
using Elblik.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Elblik.Cli.Output;

internal sealed record CliError(
    string Code,
    string Message,
    int? HttpStatus = null,
    string? RequestId = null,
    double? RetryAfterSeconds = null
);

internal sealed class CommandOutput(
    bool json,
    bool interactive,
    TextWriter stdout,
    TextWriter stderr,
    Stream bytes,
    TextReader input,
    IAnsiConsole console
)
{
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
    internal bool Json => json;
    internal bool Interactive => interactive && !json;
    internal IAnsiConsole Console => console;
    internal TextReader Input => input;
    internal bool CanReadRedirectedToken =>
        !ReferenceEquals(input, System.Console.In) || System.Console.IsInputRedirected;
    internal bool Written { get; private set; }

    internal int Data<T>(
        T data,
        bool complete = true,
        object? metadata = null,
        Action? human = null
    )
    {
        Written = true;
        if (json)
            stdout.WriteLine(
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        complete,
                        data,
                        metadata,
                        errors = complete
                            ? Array.Empty<CliError>()
                            : new[]
                            {
                                new CliError(
                                    "partial_results",
                                    "Inspect per-meter/window errors in data and metadata."
                                ),
                            },
                    },
                    Wire
                )
            );
        else if (human is not null)
            human();
        else
            console.Write(new Text(JsonSerializer.Serialize(data, Wire) + Environment.NewLine));
        return complete ? 0 : 4;
    }

    internal int Failure(Exception ex)
    {
        var (code, error) = ErrorClassification.Classify(ex);
        Written = true;
        if (json)
            stdout.WriteLine(
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        complete = false,
                        data = (object?)null,
                        metadata = (object?)null,
                        errors = new[] { error },
                    },
                    Wire
                )
            );
        else
            stderr.WriteLine($"{error.Code}: {error.Message}");
        return code;
    }

    internal void Table(string[] headers, IEnumerable<string?[]> rows)
    {
        var table = new Table().Border(TableBorder.Simple);
        foreach (var header in headers)
            table.AddColumn(header);
        foreach (var row in rows)
            table.AddRow(row.Select(value => new Text(Clean(value))).ToArray());
        console.Write(table);
    }

    internal async Task<int> ExportAsync(byte[] content, string? path, CancellationToken ct)
    {
        Written = true;
        if (path is null)
        {
            await bytes.WriteAsync(content, ct);
            await bytes.FlushAsync(ct);
        }
        else
            await SafeExport.WriteAsync(path, content, ct);
        return 0;
    }

    private static string Clean(string? value) =>
        value is null ? "—" : string.Concat(value.Where(c => !char.IsControl(c)));
}
