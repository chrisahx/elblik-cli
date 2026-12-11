using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using Elblik.Cli;
using Elblik.Cli.Auth;
using Elblik.Cli.Storage;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Tests.Cli;

public sealed class HeadlessAuthTests
{
    internal sealed class Vault : INativeKeys
    {
        internal readonly Dictionary<string, byte[]> Entries = [];
        internal Exception? Failure;
        internal bool DropWrites;
        internal bool FailDelete;
        internal int Calls;
        internal int Deletes;

        public byte[]? Get(string name)
        {
            Calls++;
            if (Failure is not null)
                throw Failure;
            return Entries.TryGetValue(name, out var key) ? key.ToArray() : null;
        }

        public void Set(string name, byte[] key)
        {
            Calls++;
            if (Failure is not null)
                throw Failure;
            if (!DropWrites)
                Entries[name] = key.ToArray();
        }

        public void Delete(string name)
        {
            Deletes++;
            if (FailDelete)
                throw new IOException("locked");
            Entries.Remove(name);
        }
    }

    private sealed class Setup : IDisposable
    {
        private readonly TempDirectory _temp = new();
        internal readonly Vault Vault = new();
        internal readonly Dictionary<string, string?> Environment = [];
        internal readonly FakeHandler Handler;
        internal readonly HttpClient Http;
        internal LocalStore Store { get; }
        internal string Root { get; }

        internal Setup()
        {
            Store = new(Path.Combine(_temp.Path, "data"));
            Root = Path.Combine(_temp.Path, "config");
            Environment["XDG_CONFIG_HOME"] = Root;
            Handler = new(
                (r, ct) => Task.FromResult(FakeHandler.Json("""{"result":"access-secret"}"""))
            );
            Http = new(Handler);
        }

        internal string? Env(string name) => Environment.GetValueOrDefault(name);

        internal LocalAuth Auth() =>
            new(new(Http, new FixedClock()), Store, new(Env, Vault), Env, new FixedClock());

        internal string KeyPath => Path.Combine(Root, "elblik", "keys", Store.StoreId + ".key");

        internal void NoVault() => Vault.Failure = new IOException("unavailable or locked");

        public void Dispose()
        {
            Http.Dispose();
            Handler.Dispose();
            _temp.Dispose();
        }
    }

    [Fact]
    public async Task NativeIsPreferredAndScopedAndLogoutDoesNotAffectOtherStores()
    {
        using var setup = new Setup();
        Assert.False(await setup.Auth().SetAsync("refresh", default));
        Assert.Equal(TokenKeys.Native, (await setup.Auth().StatusAsync(default)).KeyProvider);
        Assert.False(Directory.Exists(setup.Root));
        var originalSlot = Assert.Single(setup.Vault.Entries).Key;
        using var other = new TempDirectory();
        var store = new LocalStore(other.Path);
        var auth = new LocalAuth(
            new(setup.Http, new FixedClock()),
            store,
            new(setup.Env, setup.Vault),
            setup.Env,
            new FixedClock()
        );
        await auth.SetAsync("other", default);
        Assert.Equal(2, setup.Vault.Entries.Count);
        await auth.LogoutAsync(default);
        Assert.Equal(originalSlot, Assert.Single(setup.Vault.Entries).Key);
        Assert.Equal("access-secret", await setup.Auth().GetAccessTokenAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileFallbackSurvivesFreshInstancesAndOnlyWarnsOnce(bool dropWrites)
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        if (dropWrites)
            setup.Vault.DropWrites = true;
        else
            setup.NoVault();
        Assert.True(await setup.Auth().SetAsync("refresh", default));
        Assert.Equal(32, new FileInfo(setup.KeyPath).Length);
        Assert.Equal((UnixFileMode)384, File.GetUnixFileMode(setup.KeyPath));
        Assert.Equal(
            (UnixFileMode)448,
            File.GetUnixFileMode(Path.GetDirectoryName(setup.KeyPath)!)
        );
        var key = await File.ReadAllBytesAsync(setup.KeyPath);
        setup.Environment["XDG_CONFIG_HOME"] = Path.Combine(setup.Root, "changed");
        Assert.Equal("access-secret", await setup.Auth().GetAccessTokenAsync());
        Assert.False(await setup.Auth().SetAsync("replacement", default));
        Assert.Equal(key, await File.ReadAllBytesAsync(setup.KeyPath));
        await setup.Auth().LogoutAsync(default);
        Assert.False(File.Exists(setup.KeyPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("AA==")]
    public async Task InvalidExplicitOverridesNeverFallBackOrExchange(string value)
    {
        using var setup = new Setup();
        setup.Environment["ELBLIK_ENCRYPTION_KEY"] = value;
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() =>
            setup.Auth().SetAsync("refresh", default)
        );
        Assert.Equal(0, setup.Handler.Calls);
        Assert.Equal(0, setup.Vault.Calls);
        Assert.False(Directory.Exists(setup.Root));
    }

    [Fact]
    public async Task CancellationIsNotVaultUnavailability()
    {
        using var setup = new Setup();
        setup.Vault.Failure = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            setup.Auth().SetAsync("refresh", default)
        );
        Assert.Equal(0, setup.Handler.Calls);
        Assert.False(Directory.Exists(setup.Root));
    }

    [Fact]
    public async Task InvalidNativeEntryIsNotOverwritten()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        var slot = "token-encryption-v2-" + setup.Store.StoreId;
        setup.Vault.Entries[slot] = [1];
        Assert.True(await setup.Auth().SetAsync("refresh", default));
        Assert.Equal(new byte[] { 1 }, setup.Vault.Entries[slot]);
    }

    [Theory]
    [InlineData("os-v1")]
    [InlineData("external-v1")]
    public async Task LegacyMigrationPreservesPayloadAndSharedOrExternalKey(string provider)
    {
        using var setup = new Setup();
        var key = RandomNumberGenerator.GetBytes(32);
        setup.Vault.Entries["token-encryption-v1"] = key;
        setup.Environment["ELBLIK_ENCRYPTION_KEY"] = Convert.ToBase64String(key);
        var payload = TokenCipher.Encrypt(new("refresh", "legacy-access"), key);
        await using (var stateLock = await setup.Store.LockAsync(default))
        {
            // Construct a genuine pre-migration database.
            // Do not retain a pooled handle: Windows must be able to delete the
            // database when the temporary test directory is disposed.
            var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = setup.Store.DatabasePath,
                Pooling = false,
            };
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                connectionString.ToString()
            );
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE __EFMigrationsHistory (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL);
                INSERT INTO __EFMigrationsHistory VALUES ('20261210122723_InitialCredentials','10.0.15');
                CREATE TABLE Credentials (Id INTEGER NOT NULL PRIMARY KEY CHECK(Id=1), Payload BLOB NOT NULL, KeyProvider TEXT NOT NULL, AccessReuseUntil TEXT NULL, RefreshExpiresAt TEXT NULL);
                INSERT INTO Credentials VALUES (1,$payload,$provider,$deadline,NULL);
                """;
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$provider", provider);
            command.Parameters.AddWithValue(
                "$deadline",
                new FixedClock().GetUtcNow().AddHours(12).ToString("O")
            );
            await command.ExecuteNonQueryAsync();
        }
        Assert.Equal("legacy-access", await setup.Auth().GetAccessTokenAsync());
        await using (var stateLock = await setup.Store.LockAsync(default))
        await using (var db = await setup.Store.OpenAsync(default))
            Assert.Equal(payload, (await db.Credentials.SingleAsync()).Payload);
        await setup.Auth().LogoutAsync(default);
        Assert.Equal(0, setup.Vault.Deletes);
        Assert.Equal(key, setup.Vault.Entries["token-encryption-v1"]);
        Assert.Equal(Convert.ToBase64String(key), setup.Env("ELBLIK_ENCRYPTION_KEY"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong")]
    [InlineData("corrupt")]
    [InlineData("unknown")]
    public async Task ExistingCredentialsFailClosedBeforeExchange(string failure)
    {
        using var setup = new Setup();
        await setup.Auth().SetAsync("refresh", default);
        if (failure == "missing")
            setup.Vault.Entries.Clear();
        if (failure == "wrong")
            setup.Vault.Entries[Assert.Single(setup.Vault.Entries).Key] =
                RandomNumberGenerator.GetBytes(32);
        await using (var stateLock = await setup.Store.LockAsync(default))
        await using (var db = await setup.Store.OpenAsync(default))
        {
            var row = await db.Credentials.SingleAsync();
            if (failure == "corrupt")
            {
                var damaged = row.Payload.ToArray();
                damaged[^1] ^= 1;
                row.Payload = damaged;
            }
            if (failure == "unknown")
                row.KeyProvider = "unknown";
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() =>
            setup.Auth().SetAsync("replacement", default)
        );
        Assert.Equal(1, setup.Handler.Calls);
        Assert.False(Directory.Exists(setup.Root));
    }

    [Fact]
    public async Task OrphansAreReusedButPartialAndUnsafeOrphansAreNotRepaired()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        setup.NoVault();
        var key = FileKeys.LoadOrCreate(setup.Root, setup.Store.StoreId);
        Assert.True(await setup.Auth().SetAsync("refresh", default));
        Assert.Equal(key, await File.ReadAllBytesAsync(setup.KeyPath));
        await setup.Auth().LogoutAsync(default);
        await File.WriteAllBytesAsync(setup.KeyPath, [1]);
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)384);
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(setup.KeyPath));
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)420);
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        Assert.Equal((UnixFileMode)420, File.GetUnixFileMode(setup.KeyPath));
        Assert.Equal(1, setup.Handler.Calls);
    }

    [Fact]
    public async Task LinksAndFifosAreRejectedWithoutBlocking()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        setup.NoVault();
        _ = FileKeys.LoadOrCreate(setup.Root, setup.Store.StoreId);
        File.Delete(setup.KeyPath);
        File.CreateSymbolicLink(setup.KeyPath, "/dev/zero");
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        File.Delete(setup.KeyPath);
        Assert.Equal(0, MkFifo(setup.KeyPath, 384));
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        File.Delete(setup.KeyPath);
        var original = Path.Combine(setup.Root, "original");
        await File.WriteAllBytesAsync(original, new byte[32]);
        File.SetUnixFileMode(original, (UnixFileMode)384);
        Assert.Equal(0, Link(original, setup.KeyPath));
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        File.Delete(setup.KeyPath);
        var directory = Path.GetDirectoryName(setup.KeyPath)!;
        Directory.Delete(directory);
        Directory.CreateSymbolicLink(directory, setup.Store.DirectoryPath);
        await Assert.ThrowsAnyAsync<IOException>(() => setup.Auth().SetAsync("refresh", default));
        Assert.Equal(0, setup.Handler.Calls);
    }

    [Fact]
    public async Task CleanupFailureCommitsMarkerAndRetryUsesOriginalRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        setup.NoVault();
        await setup.Auth().SetAsync("refresh", default);
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)420);
        await Assert.ThrowsAsync<KeyCleanupPendingException>(() =>
            setup.Auth().LogoutAsync(default)
        );
        Assert.Equal("not_configured", (await setup.Auth().StatusAsync(default)).State);
        setup.Environment["XDG_CONFIG_HOME"] = Path.Combine(setup.Root, "different");
        await Assert.ThrowsAsync<KeyCleanupPendingException>(() =>
            setup.Auth().SetAsync("refresh", default)
        );
        Assert.Equal(1, setup.Handler.Calls);
        await using (var stateLock = await setup.Store.LockAsync(default))
        await using (var db = await setup.Store.OpenAsync(default))
            Assert.Equal(setup.Root, (await db.PendingKeyCleanups.SingleAsync()).FileConfigRoot);
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)384);
        // Simulate a crash after deletion but before marker clearing.
        File.Delete(setup.KeyPath);
        await setup.Auth().LogoutAsync(default);
        await using (var stateLock = await setup.Store.LockAsync(default))
        await using (var db = await setup.Store.OpenAsync(default))
            Assert.False(await db.PendingKeyCleanups.AnyAsync());
    }

    [Fact]
    public async Task NativeCleanupFailureIsRetryableAfterCredentialRemoval()
    {
        using var setup = new Setup();
        await setup.Auth().SetAsync("refresh", default);
        setup.Vault.FailDelete = true;
        await Assert.ThrowsAsync<KeyCleanupPendingException>(() =>
            setup.Auth().LogoutAsync(default)
        );
        await Assert.ThrowsAsync<KeyCleanupPendingException>(() =>
            setup.Auth().SetAsync("replacement", default)
        );
        setup.Vault.FailDelete = false;
        await setup.Auth().LogoutAsync(default);
        Assert.Empty(setup.Vault.Entries);
    }

    [Fact]
    public async Task SetupHoldsLockAcrossExchangeAndCancellation()
    {
        using var setup = new Setup();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new FakeHandler(
            async (r, ct) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
                return FakeHandler.Json("""{"result":"access"}""");
            }
        );
        using var http = new HttpClient(handler);
        var auth = new LocalAuth(
            new(http, new FixedClock()),
            setup.Store,
            new(setup.Env, setup.Vault),
            setup.Env,
            new FixedClock()
        );
        var setting = auth.SetAsync("refresh", default);
        await entered.Task;
        using var timeout = new CancellationTokenSource(150);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var stateLock = await setup.Store.LockAsync(timeout.Token);
        });
        release.SetResult();
        await setting;
        Assert.Equal("access", await setup.Auth().GetAccessTokenAsync());
    }

    [Fact]
    public void StorePathAliasesShareIdentityAndLinksAreRejected()
    {
        using var temp = new TempDirectory();
        var direct = new LocalStore(Path.Combine(temp.Path, "data"));
        var alias = new LocalStore(Path.Combine(temp.Path, ".", "ignored", "..", "data"));
        Assert.Equal(direct.StoreId, alias.StoreId);
        if (OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(direct.DirectoryPath);
        var linked = Path.Combine(temp.Path, "linked");
        Directory.CreateSymbolicLink(linked, direct.DirectoryPath);
        Assert.Throws<IOException>(() => new LocalStore(linked).DirectoryPath);
    }

    [Theory]
    [InlineData("ELBLIK_ACCESS_TOKEN")]
    [InlineData("ELBLIK_REFRESH_TOKEN")]
    public async Task StatelessModesNeverAccessKeysOrDatabase(string mode)
    {
        using var setup = new Setup();
        setup.Environment[mode] = "environment-secret";
        setup.Vault.Failure = new InvalidOperationException("must not probe");
        Assert.NotEmpty(await setup.Auth().GetAccessTokenAsync());
        await setup.Auth().StatusAsync(default);
        Assert.False(Directory.Exists(setup.Store.DirectoryPath));
        Assert.False(Directory.Exists(setup.Root));
        Assert.Equal(0, setup.Vault.Calls);
    }

    [Fact]
    public async Task CommandWarningsStatusAndCleanupDiagnosticsAreSingleSafeEnvelopes()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        setup.NoVault();
        async Task<(int Code, JsonElement Json)> Run(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var bytes = new MemoryStream();
            var code = await CliApplication.RunAsync(
                [.. args, "--json"],
                setup.Http,
                setup.Store.DirectoryPath,
                setup.Env,
                output,
                error,
                bytes,
                new StringReader("refresh-secret\n"),
                false,
                new FixedClock(),
                default,
                setup.Vault
            );
            Assert.Equal("", error.ToString());
            Assert.DoesNotContain("secret", output.ToString());
            using var document = JsonDocument.Parse(output.ToString());
            return (code, document.RootElement.Clone());
        }
        var first = await Run("auth", "set-token");
        Assert.Equal(0, first.Code);
        Assert.Equal(
            "file_key_storage",
            first.Json.GetProperty("data").GetProperty("warnings")[0].GetString()
        );
        Assert.Equal(
            0,
            (await Run("auth", "set-token"))
                .Json.GetProperty("data")
                .GetProperty("warnings")
                .GetArrayLength()
        );
        var calls = setup.Vault.Calls;
        Assert.Equal(
            "file-v1",
            (await Run("auth", "status"))
                .Json.GetProperty("data")
                .GetProperty("keyProvider")
                .GetString()
        );
        await Run("doctor");
        Assert.Equal(calls, setup.Vault.Calls);
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)420);
        var logout = await Run("auth", "logout");
        Assert.Equal(1, logout.Code);
        Assert.Equal(
            "key_cleanup_pending",
            logout.Json.GetProperty("errors")[0].GetProperty("code").GetString()
        );
        File.SetUnixFileMode(setup.KeyPath, (UnixFileMode)384);
        Assert.Equal(0, (await Run("auth", "logout")).Code);
    }

    [Fact]
    public void PrivateKeyFilesValidatePlatformPermissionsWithoutRepair()
    {
        using var temp = new TempDirectory();
        var root = temp.Path;
        if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal))
            root = "/private" + root;
        var id = new string('a', 64);
        var key = FileKeys.LoadOrCreate(root, id);
        var path = Path.Combine(
            root,
            OperatingSystem.IsLinux() ? "elblik" : "elblik-cli",
            "keys",
            id + ".key"
        );
        Assert.Equal(key, FileKeys.Load(root, id));
        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            Assert.Equal(
                identity.User,
                security.GetOwner(typeof(System.Security.Principal.SecurityIdentifier))
            );
            var original = security.GetSecurityDescriptorBinaryForm();
            security.AddAccessRule(
                new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier("S-1-1-0"),
                    System.Security.AccessControl.FileSystemRights.Read,
                    System.Security.AccessControl.AccessControlType.Allow
                )
            );
            new FileInfo(path).SetAccessControl(security);
            Assert.ThrowsAny<IOException>(() => FileKeys.Load(root, id));
            security.SetSecurityDescriptorBinaryForm(original);
            new FileInfo(path).SetAccessControl(security);
        }
        else
        {
            Assert.Equal((UnixFileMode)384, File.GetUnixFileMode(path));
            File.SetUnixFileMode(path, (UnixFileMode)420);
            Assert.ThrowsAny<IOException>(() => FileKeys.Load(root, id));
            Assert.Equal((UnixFileMode)420, File.GetUnixFileMode(path));
            File.SetUnixFileMode(path, (UnixFileMode)384);
        }
        FileKeys.Delete(root, id);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MacKeyStorageRejectsExtendedAclWithoutRepair(bool directory)
    {
        if (!OperatingSystem.IsMacOS())
            return;
        using var temp = new TempDirectory();
        var root = temp.Path;
        if (root.StartsWith("/var/", StringComparison.Ordinal))
            root = "/private" + root;
        var id = new string('b', 64);
        var key = FileKeys.LoadOrCreate(root, id);
        var keys = Path.Combine(root, "elblik-cli", "keys");
        var target = directory ? keys : Path.Combine(keys, id + ".key");
        void Chmod(params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo("/bin/chmod")
            {
                UseShellExecute = false,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.ArgumentList.Add(target);
            using var process = System.Diagnostics.Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        Chmod("+a", "everyone allow read");
        try
        {
            Assert.ThrowsAny<IOException>(() => FileKeys.Load(root, id));
            // A second read must still reject it: validation must not repair the ACL.
            Assert.ThrowsAny<IOException>(() => FileKeys.Load(root, id));
        }
        finally
        {
            Chmod("-N");
        }
        Assert.Equal(key, FileKeys.Load(root, id));
        FileKeys.Delete(root, id);
    }

    [Fact]
    public async Task RejectedPortalTokenCleansOnlyItsNewFileKey()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var setup = new Setup();
        setup.NoVault();
        using var handler = new FakeHandler(
            (r, ct) =>
                Task.FromResult(FakeHandler.Json("no", System.Net.HttpStatusCode.Unauthorized))
        );
        using var http = new HttpClient(handler);
        var auth = new LocalAuth(
            new(http),
            setup.Store,
            new(setup.Env, setup.Vault),
            setup.Env,
            new FixedClock()
        );
        await Assert.ThrowsAsync<Elblik.Core.ElblikApiException>(() =>
            auth.SetAsync("invalid", default)
        );
        Assert.False(File.Exists(setup.KeyPath));
        var orphan = FileKeys.LoadOrCreate(setup.Root, setup.Store.StoreId);
        await Assert.ThrowsAsync<Elblik.Core.ElblikApiException>(() =>
            auth.SetAsync("invalid", default)
        );
        Assert.Equal(orphan, await File.ReadAllBytesAsync(setup.KeyPath));
    }

    [Fact]
    public void ConfigRootAndSeparationAreValidated()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config"
        );
        Assert.Equal(expected, FileKeys.ConfigRoot(_ => "relative"));
        using var temp = new TempDirectory();
        Assert.Equal(temp.Path, FileKeys.ConfigRoot(_ => temp.Path + "/"));
        Assert.ThrowsAny<IOException>(() =>
            FileKeys.RequireSeparateLocation(
                temp.Path,
                Path.Combine(temp.Path, "elblik", "keys", "database")
            )
        );
        Assert.ThrowsAny<IOException>(() => FileKeys.RequireSeparateLocation(temp.Path, temp.Path));
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo(string path, int mode);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string source, string destination);
}
