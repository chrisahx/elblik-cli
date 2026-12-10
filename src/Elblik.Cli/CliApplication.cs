using System.Reflection;
using Elblik.Cli.Auth;
using Elblik.Cli.Commands;
using Elblik.Cli.Output;
using Elblik.Cli.Storage;
using Elblik.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Elblik.Cli;

internal static class CliApplication
{
    internal static async Task<int> RunAsync(
        string[] args,
        HttpClient http,
        string directory,
        Func<string, string?> environment,
        TextWriter stdout,
        TextWriter stderr,
        Stream bytes,
        TextReader input,
        bool interactive,
        TimeProvider clock,
        CancellationToken ct,
        INativeKeys? nativeKeys = null
    )
    {
        var optionEnd = Array.IndexOf(args, "--");
        if (optionEnd < 0)
            optionEnd = args.Length;
        var json = args.Take(optionEnd).Contains("--json", StringComparer.Ordinal);
        var commandArgs = args.Where((arg, index) => arg != "--json" || index >= optionEnd)
            .ToArray();
        using var buffer = new StringWriter();
        var console = AnsiConsole.Create(
            new AnsiConsoleSettings
            {
                Ansi = json ? AnsiSupport.No : AnsiSupport.Detect,
                Interactive =
                    json || !interactive ? InteractionSupport.No : InteractionSupport.Detect,
                Out = new AnsiConsoleOutput(json ? buffer : stdout),
            }
        );
        var output = new CommandOutput(json, interactive, stdout, stderr, bytes, input, console);
        var services = new ServiceCollection()
            .AddSingleton(http)
            .AddSingleton(environment)
            .AddSingleton(clock)
            .AddSingleton(output)
            .AddSingleton(new LocalStore(directory))
            .AddSingleton(new TokenKeys(environment, nativeKeys))
            .AddSingleton<ElblikAuthClient>()
            .AddSingleton<LocalAuth>()
            .AddSingleton<IElblikTokenProvider>(sp => sp.GetRequiredService<LocalAuth>())
            .AddSingleton<ElblikClient>();
        var app = new CommandApp(new Registrar(services));
        Configure(app, console);
        try
        {
            var code = await app.RunAsync(commandArgs, ct);
            if (code != 0 && !output.Written)
                return output.Failure(
                    new ArgumentException("Invalid command or arguments. See elblik --help.")
                );
            return json && !output.Written ? output.Data(new { text = buffer.ToString() }) : code;
        }
        catch (Exception ex)
        {
            return output.Failure(ex);
        }
    }

    private static void Configure(CommandApp app, IAnsiConsole console)
    {
        app.Configure(config =>
        {
            config.SetApplicationName("elblik");
            config.SetApplicationVersion(
                typeof(CliApplication)
                    .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                    .InformationalVersion.Split('+')[0]
            );
            config.ConfigureConsole(console);
            config.PropagateExceptions();
            config.AddBranch("auth", auth =>
            {
                auth.AddCommand<SetToken>("set-token")
                    .WithDescription("Validate and securely save a portal-created refresh token.");
                auth.AddCommand<AuthStatusCommand>("status")
                    .WithDescription(
                        "Show credential source and known lifecycle metadata; no network."
                    );
                auth.AddCommand<Logout>("logout")
                    .WithDescription("Remove local credentials; does not revoke portal tokens.");
            });
            config.AddBranch("meters", meters =>
            {
                meters
                    .AddCommand<MeterList>("list")
                    .WithDescription(
                        "Discover linked meters; --all includes eligible unlinked meters."
                    );
                meters.AddCommand<MeterShow>("show").WithDescription("Fetch meter details.");
                meters
                    .AddCommand<MeterLink>("link")
                    .WithDescription("Explicitly link a meter to your account.");
                meters
                    .AddCommand<MeterExport>("export")
                    .WithDescription("Export official master-data CSV.");
            });
            config.AddBranch<RangeSettings>("consumption", consumption =>
            {
                consumption.SetDefaultCommand<Consumption>();
                consumption
                    .AddCommand<Summary>("summary")
                    .WithDescription(
                        "Observed energy totals and highest available interval; not peak power."
                    );
                consumption
                    .AddCommand<Compare>("compare")
                    .WithDescription(
                        "Compare observed totals, keeping meters/units/directions separate."
                    );
            });
            config
                .AddCommand<ChargesCommand>("charges")
                .WithDescription(
                    "Current tariffs, subscriptions and fees; not an electricity bill."
                );
            config
                .AddCommand<Doctor>("doctor")
                .WithDescription(
                    "Check public API and local prerequisites; not account authorization."
                );
        });
    }

    private sealed class Registrar(IServiceCollection services) : ITypeRegistrar
    {
        public void Register(Type service, Type implementation) =>
            services.AddTransient(service, implementation);

        public void RegisterInstance(Type service, object implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterLazy(Type service, Func<object> factory) =>
            services.AddSingleton(service, _ => factory());

        public ITypeResolver Build() => new Resolver(services.BuildServiceProvider());
    }

    private sealed class Resolver(ServiceProvider provider) : ITypeResolver, IDisposable
    {
        public object? Resolve(Type? type) => type is null ? null : provider.GetService(type);

        public void Dispose() => provider.Dispose();
    }
}
