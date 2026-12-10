using Elblik.Cli;
using Elblik.Cli.Storage;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(60),
};
return await CliApplication.RunAsync(
    args,
    http,
    Environment.GetEnvironmentVariable("ELBLIK_DATA_DIR") ?? LocalStore.DefaultDirectory(),
    Environment.GetEnvironmentVariable,
    Console.Out,
    Console.Error,
    Console.OpenStandardOutput(),
    Console.In,
    !Console.IsInputRedirected && !Console.IsOutputRedirected,
    TimeProvider.System,
    cancellation.Token
);
