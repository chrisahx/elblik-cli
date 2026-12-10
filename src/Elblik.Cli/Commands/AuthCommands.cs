using Elblik.Cli.Auth;
using Elblik.Cli.Output;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal sealed class SetToken(LocalAuth auth, CommandOutput output) : AsyncCommand<EmptySettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        EmptySettings settings,
        CancellationToken ct
    )
    {
        auth.RequirePersistentSetup();
        if (!output.Interactive && !output.CanReadRedirectedToken)
            throw new ArgumentException(
                "Noninteractive token setup requires redirected standard input."
            );
        var token = output.Interactive
            ? output.Console.Prompt(new TextPrompt<string>("Portal refresh token:").Secret())
            : await output.Input.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException(
                "Supply a portal refresh token through redirected standard input."
            );
        await auth.SetAsync(token, ct);
        return output.Data(new { state = "stored", refreshExpiry = "unknown" });
    }
}

internal sealed class AuthStatusCommand(LocalAuth auth, CommandOutput output)
    : AsyncCommand<EmptySettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        EmptySettings settings,
        CancellationToken ct
    ) => output.Data(await auth.StatusAsync(ct));
}

internal sealed class Logout(LocalAuth auth, CommandOutput output) : AsyncCommand<EmptySettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        EmptySettings settings,
        CancellationToken ct
    )
    {
        await auth.LogoutAsync(ct);
        return output.Data(
            new
            {
                state = "local_credentials_removed",
                remoteRevocation = false,
                secureErasureGuaranteed = false,
            }
        );
    }
}
