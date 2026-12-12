using System.Reflection;
using Elblik.Cli.Auth;
using Elblik.Cli.Commands;
using Elblik.Cli.Help;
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
                // CI profile enrichers can override AnsiSupport.No and add escape sequences.
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !json },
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
            config.SetHelpProvider(new CliHelpProvider(config.Settings));
            config.AddExample("auth", "set-token");
            config.AddExample("meters", "list");
            config.AddExample("consumption", "--meter", HelpNotes.MeterId, "--month", "2025-02");
            config.AddBranch("auth", auth =>
            {
                auth.SetDescription(
                    "Set up portal credentials, inspect their source, or remove a saved login."
                );
                auth.AddCommand<SetToken>("set-token")
                    .WithDescription("Validate and save a portal-created refresh token.")
                    .WithExample("auth", "set-token");
                auth.AddCommand<AuthStatusCommand>("status")
                    .WithDescription(
                        "Show credential source and known lifecycle metadata; no network."
                    )
                    .WithExample("auth", "status", "--json");
                auth.AddCommand<Logout>("logout")
                    .WithDescription("Remove local credentials; does not revoke portal tokens.")
                    .WithExample("auth", "logout");
            });
            config.AddBranch("meters", meters =>
            {
                meters.SetDescription(
                    "Discover meters, inspect details, explicitly link an account, or export data."
                );
                meters
                    .AddCommand<MeterList>("list")
                    .WithDescription(
                        "Discover linked meters; --all includes eligible unlinked meters."
                    )
                    .WithExample("meters", "list")
                    .WithExample("meters", "list", "--all", "--json");
                meters
                    .AddCommand<MeterShow>("show")
                    .WithDescription("Fetch details for one meter ID.")
                    .WithExample("meters", "show", HelpNotes.MeterId);
                meters
                    .AddCommand<MeterLink>("link")
                    .WithDescription("Explicitly link a meter to your account.")
                    .WithExample("meters", "link", HelpNotes.MeterId)
                    .WithExample("meters", "link", HelpNotes.MeterId, "--yes", "--json");
                meters
                    .AddCommand<MeterExport>("export")
                    .WithDescription("Export official meter master-data CSV.")
                    .WithExample(
                        "meters",
                        "export",
                        "--meter",
                        HelpNotes.MeterId,
                        "--format",
                        "csv",
                        "--output",
                        "meters.csv"
                    );
            });
            config.AddBranch<RangeSettings>("consumption", consumption =>
            {
                consumption.SetDescription(
                    "Fetch historical consumption/production readings, summarize, or compare periods."
                );
                consumption.AddExample(
                    "consumption",
                    "--meter",
                    HelpNotes.MeterId,
                    "--month",
                    "2025-02"
                );
                consumption.AddExample(
                    "consumption",
                    "--meter",
                    HelpNotes.MeterId,
                    "--meter",
                    "000000000000000002",
                    "--year",
                    "2025",
                    "--json"
                );
                consumption.AddExample(
                    "consumption",
                    "--meter",
                    HelpNotes.MeterId,
                    "--month",
                    "2025-02",
                    "--format",
                    "csv",
                    "--output",
                    "readings.csv"
                );
                consumption.SetDefaultCommand<Consumption>();
                consumption
                    .AddCommand<Summary>("summary")
                    .WithDescription(
                        "Summarize observed energy and the highest interval; not peak power."
                    )
                    .WithExample(
                        "consumption",
                        "summary",
                        "--meter",
                        HelpNotes.MeterId,
                        "--month",
                        "2025-02",
                        "--json"
                    );
                consumption
                    .AddCommand<Compare>("compare")
                    .WithDescription(
                        "Compare observed totals, keeping meters/units/directions separate."
                    )
                    .WithExample(
                        "consumption",
                        "compare",
                        "--meter",
                        HelpNotes.MeterId,
                        "--from",
                        "2025-02-01",
                        "--to",
                        "2025-03-01",
                        "--against-from",
                        "2024-02-01",
                        "--against-to",
                        "2024-03-01",
                        "--json"
                    );
            });
            config
                .AddCommand<ChargesCommand>("charges")
                .WithDescription(
                    "Fetch current/future tariffs, subscriptions and fees; not an electricity bill."
                )
                .WithExample("charges", "--meter", HelpNotes.MeterId, "--json")
                .WithExample(
                    "charges",
                    "--meter",
                    HelpNotes.MeterId,
                    "--format",
                    "csv",
                    "--output",
                    "charges.csv"
                );
            config
                .AddCommand<Doctor>("doctor")
                .WithDescription(
                    "Check public API health and local metadata; not account authorization."
                )
                .WithExample("doctor", "--json");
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
