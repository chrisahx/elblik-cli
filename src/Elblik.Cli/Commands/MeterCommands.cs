using Elblik.Cli.Output;
using Elblik.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal sealed class MeterList(ElblikClient client, CommandOutput output)
    : AsyncCommand<ListSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ListSettings settings,
        CancellationToken ct
    )
    {
        var meters = await client.ListMetersAsync(settings.All, ct);
        return output.Data(meters, human: () =>
            output.Table(
                ["ID", "Type", "Linked", "Street", "City"],
                meters.Select(m =>
                    new[]
                    {
                        m.MeteringPointId,
                        m.TypeOfMP,
                        m.HasRelation.ToString(),
                        m.StreetName,
                        m.CityName,
                    }
                )
            )
        );
    }
}

internal sealed class MeterShow(ElblikClient client, CommandOutput output)
    : AsyncCommand<IdSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        IdSettings settings,
        CancellationToken ct
    )
    {
        var results = await client.GetDetailsAsync([settings.Id], ct);
        return output.Data(results, results.All(r => r.Success));
    }
}

internal sealed class MeterLink(ElblikClient client, CommandOutput output)
    : AsyncCommand<LinkSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        LinkSettings settings,
        CancellationToken ct
    )
    {
        if (settings.Id.Length != 18 || settings.Id.Any(c => c < '0' || c > '9'))
            throw new ArgumentException("Supply an 18-digit meter ID.");
        if (!settings.Yes)
        {
            if (!output.Interactive)
                throw new ArgumentException("Noninteractive linking requires --yes.");
            if (!output.Console.Confirm($"Link meter {settings.Id}?", false))
                return output.Data(new { linked = false, reason = "cancelled_by_user" });
        }
        var result = await client.LinkMetersAsync([settings.Id], ct);
        return output.Data(result, result.All(r => r.Success));
    }
}

internal sealed class MeterExport(ElblikClient client, CommandOutput output)
    : AsyncCommand<ExportSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ExportSettings settings,
        CancellationToken ct
    )
    {
        settings.ValidateExport(output.Json, true);
        return await output.ExportAsync(
            await client.ExportMasterDataAsync(settings.Meters, ct),
            settings.Output,
            ct
        );
    }
}

internal sealed class ChargesCommand(ElblikClient client, CommandOutput output)
    : AsyncCommand<ExportSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ExportSettings settings,
        CancellationToken ct
    )
    {
        if (settings.ValidateExport(output.Json))
            return await output.ExportAsync(
                await client.ExportChargesAsync(settings.Meters, ct),
                settings.Output,
                ct
            );
        var results = await client.GetChargesAsync(settings.Meters, ct);
        return output.Data(
            results,
            results.All(r => r.Success),
            new { scope = "current_and_future_links_not_a_bill" }
        );
    }
}
