using Elblik.Cli.Auth;
using Elblik.Cli.Output;
using Elblik.Core;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal sealed record DoctorComponent(
    string Component,
    bool? Ok,
    object? Details = null,
    string? ErrorCode = null
);

internal sealed class Doctor(ElblikClient client, LocalAuth auth, CommandOutput output)
    : AsyncCommand<EmptySettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        EmptySettings settings,
        CancellationToken ct
    )
    {
        DoctorComponent[] components =
        [
            await PublicHealthAsync(ct),
            await LocalStateAsync(ct),
            new(
                "credential_store",
                null,
                new
                {
                    state = "not_probed",
                    requirement = "New saved logins prefer the OS vault, with automatic private file-key fallback, or use an explicit external key. Metadata only; key usability is not probed.",
                }
            ),
        ];
        return output.Data(components, components.All(c => c.Ok is not false));
    }

    private async Task<DoctorComponent> PublicHealthAsync(CancellationToken ct)
    {
        try
        {
            return new(
                "public_api",
                await client.IsAliveAsync(ct),
                new { accountAccessVerified = false }
            );
        }
        catch (ElblikApiException ex)
        {
            return new("public_api", false, ErrorCode: ex.Code);
        }
    }

    private async Task<DoctorComponent> LocalStateAsync(CancellationToken ct)
    {
        try
        {
            return new("authentication_metadata", true, await auth.StatusAsync(ct));
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or AuthenticationRequiredException
            )
        {
            return new("local_state", false, ErrorCode: "local_state_unavailable");
        }
    }
}
