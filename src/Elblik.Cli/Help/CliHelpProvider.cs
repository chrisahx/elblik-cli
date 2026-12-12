using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Elblik.Cli.Help;

internal sealed class CliHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    // Defaults are described inline; avoid a mostly empty column on narrow terminals.
    protected override bool ShowOptionDefaultValues => false;

    public override IEnumerable<IRenderable> GetOptions(ICommandModel model, ICommandInfo? command)
    {
        var options = base.GetOptions(model, command is null ? null : new HelpCommand(command));
        // --json is handled before Spectre parses arguments, not registered as a
        // competing parser option. Show its contract on every help page.
        return options.Append(new Text("\nGLOBAL OPTION:\n    " + HelpNotes.Json + "\n"));
    }

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        yield return new Text("\nNOTES:\n" + HelpNotes.For(HelpCommand.Path(command)) + "\n");
    }
}
