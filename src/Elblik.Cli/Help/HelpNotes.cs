namespace Elblik.Cli.Help;

internal static class HelpNotes
{
    internal const string MeterId = "000000000000000001";

    internal const string Json =
        "--json: emit one schemaVersion=1 JSON envelope without ANSI or prompts. "
        + "Use anywhere before --. Help/version return an envelope containing text. "
        + "Cannot be combined with --format csv.";

    internal const string Meter =
        "Example meter IDs are placeholders; replace them with IDs from elblik meters list. "
        + "Keep IDs as 18-digit strings, including leading zeroes. Read commands never link meters.";

    internal const string Range =
        "Select explicit --meter IDs and a date range. Retention is the previous five calendar years "
        + "plus the current year; unsupported years are rejected, not clamped. "
        + "Structured ranges fetch sequential bounded windows. Timestamps remain UTC. "
        + "Request timezone and boundary inclusivity are unverified: inspect returned intervals and warnings. "
        + "Request success does not prove measurement coverage; missing quantities are not zero.";

    internal const string Csv =
        "CSV is the official opaque export, not normalized JSON columns. It goes to stdout unless "
        + "--output names a new file; existing paths are refused. Protect exports containing personal data.";

    internal static string For(string path) =>
        path switch
        {
            "" =>
                "Access Eloverblik historical consumption/production and tariffs, not live monitoring or billing. "
                    + "Start with auth set-token, then meters list, then consumption with explicit meter IDs. "
                    + "Use elblik <command> --help for details. See README.md and docs/agent-usage.md in the repository.",
            "auth" =>
                "Create a refresh token manually in the Eloverblik portal under data sharing. "
                    + "There is no browser/OAuth login. Never pass secrets as command-line arguments. "
                    + "ELBLIK_ACCESS_TOKEN or ELBLIK_REFRESH_TOKEN provides stateless authentication; setting both is rejected.",
            "auth set-token" =>
                "First create a refresh token in the Eloverblik portal under data sharing. "
                    + "Interactive setup uses a hidden prompt; noninteractive/JSON setup reads one line from redirected stdin. "
                    + "For example: your-secret-manager-command | elblik auth set-token --json "
                    + "(replace your-secret-manager-command with your manager's secret retrieval command). "
                    + "Never put a token in command arguments or logs. Unset ELBLIK_ACCESS_TOKEN and ELBLIK_REFRESH_TOKEN "
                    + "before persistent setup. The new token is validated before working credentials are replaced. "
                    + "Saved tokens are encrypted; new logins prefer the OS vault with private file-key fallback. "
                    + "See README.md for storage and key-recovery details.",
            "auth status" =>
                "Reports credential source and known lifecycle metadata without network calls, "
                    + "decryption, or token disclosure. This does not verify token validity or account authorization.",
            "auth logout" =>
                "Removes local credentials only. It does not revoke portal tokens, unset "
                    + "environment overrides, or guarantee secure erasure. Unset environment tokens and revoke "
                    + "portal tokens separately when needed.",
            "meters" => Meter
                + " Listing and showing meters do not change account relationships; only link does.",
            "meters list" =>
                "Lists linked meters by default. --all also includes eligible unlinked meters; "
                    + "it is not a pagination option and does not link meters. "
                    + Meter,
            "meters show" => "Fetch meter details for the required positional <id>. " + Meter,
            "meters link" =>
                "Changes the account relationship; only run with explicit authorization. "
                    + "Supply the required positional <id>. Confirm interactively or supply --yes when "
                    + "noninteractive or using --json. "
                    + Meter,
            "meters export" =>
                "Supply at least one --meter (repeat for multiple meters) and --format csv. "
                    + Csv
                    + " "
                    + Meter,
            "consumption" =>
                "The default command returns consumption/production readings, preserving units and direction. "
                    + "Use --from and --to, --year, or --month; do not combine these modes. "
                    + "Human-readable output is the default; --json includes window errors and warnings. "
                    + "CSV has a single-request 730-day range limit; use structured output for longer ranges. "
                    + Range
                    + " "
                    + Csv
                    + " "
                    + Meter,
            "consumption summary" =>
                "Use --from and --to, --year, or --month; do not combine these modes. "
                    + "Returns observed energy totals and the highest available interval with its resolution, "
                    + "not instantaneous peak power or proven complete usage. Meters, units, and directions remain separate. "
                    + "Human/JSON output only; --format and --output are unsupported (no CSV). "
                    + Range
                    + " "
                    + Meter,
            "consumption compare" =>
                "Requires --from/--to for the current period and --against-from/--against-to "
                    + "for the baseline, using the same aggregation. Human/JSON output only; --year, --month, "
                    + "--format, and --output are unsupported (no CSV). Meters, units, and directions remain separate. "
                    + "Zero/missing baselines produce null percent change. Unknown coverage and unequal durations "
                    + "do not establish a like-for-like comparison. "
                    + Range
                    + " "
                    + Meter,
            "charges" =>
                "Supply at least one --meter (repeat for multiple meters). Returns current/future linked "
                    + "tariffs, subscriptions, and fees, not historical bill calculations or a complete electricity bill. "
                    + "Human/JSON output by default, or --format csv for official CSV. "
                    + Csv
                    + " "
                    + Meter,
            "doctor" =>
                "Checks public API health over the network and reads local authentication metadata. "
                    + "It does not verify account authorization or probe credential-key usability. "
                    + "Use auth status for an offline metadata-only check.",
            _ => "",
        };
}
