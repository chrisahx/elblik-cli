using Spectre.Console.Cli.Help;

namespace Elblik.Cli.Help;

// A help-only view: inherited options are parsed by Spectre but omitted from its
// subcommand option lists. Never mutate the parser's command model to fix help.
internal sealed class HelpCommand(ICommandInfo command) : ICommandInfo
{
    public string Name => command.Name;
    public string? Description => command.Description;
    public bool IsBranch => command.IsBranch;
    public bool IsDefaultCommand => command.IsDefaultCommand;
    public bool IsHidden => command.IsHidden;
    public ICommandInfo? Parent => command.Parent;
    public IReadOnlyList<string[]> Examples => command.Examples;
    public IReadOnlyList<ICommandInfo> Commands => command.Commands;
    public ICommandInfo? DefaultCommand => command.DefaultCommand;

    public IReadOnlyList<ICommandParameter> Parameters { get; } =
        Ancestors(command)
            .Reverse()
            .SelectMany(c => c.Parameters)
            .Where(p => p is not ICommandOption option || IsApplicable(command, option))
            .Distinct()
            .ToArray();

    internal static string Path(ICommandInfo? command) =>
        string.Join(" ", Ancestors(command).Reverse().Select(c => c.Name));

    private static IEnumerable<ICommandInfo> Ancestors(ICommandInfo? command)
    {
        for (var current = command; current is not null; current = current.Parent)
            yield return current;
    }

    private static bool IsApplicable(ICommandInfo command, ICommandOption option)
    {
        var excluded = Path(command) switch
        {
            "consumption summary" => new[] { "format", "output" },
            "consumption compare" => new[] { "format", "output", "year", "month" },
            _ => Array.Empty<string>(),
        };
        return !option.LongNames.Any(excluded.Contains);
    }
}
