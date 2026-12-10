using System.Net;
using Elblik.Cli.Auth;
using Elblik.Cli.Storage;
using Elblik.Core;
using Spectre.Console.Cli;

namespace Elblik.Cli.Output;

internal static class ErrorClassification
{
    internal static (int Code, CliError Error) Classify(Exception ex) =>
        ex switch
        {
            ArgumentException a => (2, new CliError("invalid_arguments", a.Message)),
            CommandParseException or CommandRuntimeException => (
                2,
                new CliError(
                    "invalid_arguments",
                    "Invalid command or arguments. See elblik --help."
                )
            ),
            KeyCleanupPendingException a => (1, new CliError("key_cleanup_pending", a.Message)),
            AuthenticationRequiredException a => (
                3,
                new CliError("authentication_required", a.Message)
            ),
            ElblikApiException a => (
                a.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? 3 : 1,
                new CliError(
                    a.Code,
                    a.Message,
                    (int?)a.Status,
                    a.RequestId,
                    a.RetryAfter?.TotalSeconds
                )
            ),
            OperationCanceledException => (
                130,
                new CliError("cancelled", "The operation was cancelled.")
            ),
            KeyStorageException a => (1, new CliError("key_storage_unsafe", a.Message)),
            IOException or UnauthorizedAccessException => (
                1,
                new CliError(
                    "local_io_error",
                    "Could not access local state or export file. Check permissions, existing files and other running commands."
                )
            ),
            _ => (
                1,
                new CliError(
                    "unexpected_failure",
                    "The command could not complete. Run elblik doctor to check setup."
                )
            ),
        };
}
