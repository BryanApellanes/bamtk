using Bam.DependencyInjection;
using Bam.Mcp;
using Bam.Protocol.Client.Mcp;
using Bam.Protocol.Client.Oauth;
using Bam.Test;
using Bam.Tests.TestClasses;

namespace Bam.Tests.Unit
{
    [UnitTestMenu("McpCommand should")]
    public class McpCommandShould : UnitTestMenuContainer
    {
        public McpCommandShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void SignInOnceThenListAndCallToolsWithTheSavedSignIn()
        {
            When.A<McpCommandScenario>("signs in, keeps the client id, key and refresh token, and uses them for tools and call (bambot#476)", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    StringWriter output = new StringWriter();
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, output) { SignInTimeout = TimeSpan.FromSeconds(20) };

                    string granted = command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();
                    string requested = server.LastScopeRequested ?? string.Empty;
                    IReadOnlyList<McpTool> tools = command.ToolsAsync(null).GetAwaiter().GetResult();
                    McpToolResult call = command.CallAsync(null, "directory_list", McpCommand.SplitArguments("path=notes")).GetAwaiter().GetResult();
                    command.LoginAsync(StandInMcpServer.Resource, "mcp:read mcp:write").GetAwaiter().GetResult();

                    string saved = string.Join("\n", Directory.GetFiles(store.FolderFor(StandInMcpServer.Resource)).Select(File.ReadAllText));
                    string latestRefresh = File.ReadAllText(Directory.GetFiles(store.FolderFor(StandInMcpServer.Resource)).Single(path => Path.GetFileName(path).StartsWith("refresh-token", StringComparison.Ordinal)));
                    bool accessTokenSaved = server.IssuedSecrets.Where(secret => secret.StartsWith("at-", StringComparison.Ordinal)).Any(secret => saved.Contains(secret, StringComparison.Ordinal));
                    bool secretPrinted = server.IssuedSecrets.Any(secret => output.ToString().Contains(secret, StringComparison.Ordinal));
                    return new SignInOutcome(granted, requested, server.Registrations, server.Refreshes, string.Join(",", tools.Select(tool => tool.Name)),
                        call.Content.Single().Text, store.DefaultServer()?.ToString(), accessTokenSaved, latestRefresh.StartsWith("rt-", StringComparison.Ordinal), secretPrinted, server.LastScopeRequested, server.SessionsClosed);
                })
                .TheTest
                .ShouldPass<SignInOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the default sign-in asks for mcp:read and a refresh token ({outcome.Requested})", outcome.Requested == "mcp:read offline_access");
                    because.ItsTrue($"and is granted it ({outcome.Granted})", outcome.Granted == "mcp:read offline_access");
                    because.ItsTrue($"it registers once, even across two sign-ins ({outcome.Registrations})", outcome.Registrations == 1);
                    because.ItsTrue($"each later command refreshes with the saved refresh token ({outcome.Refreshes})", outcome.Refreshes == 2);
                    because.ItsTrue($"the tools are listed ({outcome.Tools})", outcome.Tools == "directory_list,file_read");
                    because.ItsTrue($"the call goes to the default server ({outcome.CallText})", outcome.CallText == "directory_list notes");
                    because.ItsTrue("the server becomes the default", outcome.DefaultServer == StandInMcpServer.Resource.ToString());
                    because.ItsTrue("no access token is saved", !outcome.AccessTokenSaved);
                    because.ItsTrue("the rotated refresh token is saved", outcome.RefreshSaved);
                    because.ItsTrue("no token is printed", !outcome.SecretPrinted);
                    because.ItsTrue($"a later sign-in can ask for more scopes ({outcome.SecondScope})", outcome.SecondScope == "mcp:read mcp:write offline_access");
                    because.ItsTrue($"each command closes the MCP session it opened ({outcome.SessionsClosed})", outcome.SessionsClosed == 2);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SaySignInWhenThereIsNoSignInOrItHasEnded()
        {
            When.A<McpCommandScenario>("says how to sign in when there is no server, no sign-in, or the refresh token was refused, and signs out", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    string noServer = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    string notSignedIn = Catch(() => command.ToolsAsync(new Uri("https://other.test/mcp")).GetAwaiter().GetResult());

                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();
                    server.RevokeRefreshTokens();
                    string ended = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    string afterEnded = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    string loggedOut = command.Logout(null);
                    bool folderGone = !Directory.Exists(store.FolderFor(StandInMcpServer.Resource));
                    string secondLogout = command.Logout(StandInMcpServer.Resource);
                    return new EndedOutcome(noServer, notSignedIn, ended, afterEnded, loggedOut, folderGone, secondLogout, store.DefaultServer() is null);
                })
                .TheTest
                .ShouldPass<EndedOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"with no server it says sign in first ({outcome.NoServer})", outcome.NoServer.Contains("Sign in first", StringComparison.Ordinal));
                    because.ItsTrue($"with no sign-in it names the login command ({outcome.NotSignedIn})", outcome.NotSignedIn.Contains("bam mcp login --server=https://other.test/mcp", StringComparison.Ordinal));
                    because.ItsTrue($"a refused refresh token says the sign-in ended ({outcome.Ended})", outcome.Ended.Contains("has ended", StringComparison.Ordinal));
                    because.ItsTrue($"and it's forgotten, so the next command says sign in ({outcome.AfterEnded})", outcome.AfterEnded.Contains("aren't signed in", StringComparison.Ordinal));
                    because.ItsTrue($"logout forgets the server and names the issuer it signed in with ({outcome.LoggedOut})", outcome.FolderGone && outcome.LoggedOut.Contains("disconnect bam CLI under Connected apps on https://id.test.", StringComparison.Ordinal) && !outcome.LoggedOut.Contains("whoiam", StringComparison.Ordinal));
                    because.ItsTrue($"a second logout has nothing to forget ({outcome.SecondLogout})", outcome.SecondLogout == "There was no sign-in to forget.");
                    because.ItsTrue("and the default server is cleared", outcome.DefaultCleared);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SaveARefreshTokenRotatedDuringACommand()
        {
            When.A<McpCommandScenario>("saves a refresh token that rotates partway through a command, so the next command can still refresh", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();

                    // A 90-second token can't stay good for a call that may run 5 minutes, so the call refreshes again inside the command.
                    server.ExpiresIn = 90;
                    int before = server.Refreshes;
                    string call = Catch(() => command.CallAsync(null, "directory_list", McpCommand.SplitArguments("path=notes")).GetAwaiter().GetResult().Content.Single().Text ?? string.Empty);
                    int duringCall = server.Refreshes - before;
                    string saved = File.ReadAllText(Directory.GetFiles(store.FolderFor(StandInMcpServer.Resource)).Single(path => Path.GetFileName(path).StartsWith("refresh-token", StringComparison.Ordinal)));
                    bool savedIsLatest = server.LastRefreshToken is not null && saved.Contains(server.LastRefreshToken, StringComparison.Ordinal);
                    server.ExpiresIn = 600;
                    string next = Catch(() => string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name)));
                    return new RotationOutcome(call, duringCall, savedIsLatest, next);
                })
                .TheTest
                .ShouldPass<RotationOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the call works ({outcome.Call})", outcome.Call == "directory_list notes");
                    because.ItsTrue($"and refreshed more than once inside the command ({outcome.RefreshesDuringCall})", outcome.RefreshesDuringCall > 1);
                    because.ItsTrue("the refresh token saved is the last one issued", outcome.SavedIsLatest);
                    because.ItsTrue($"so the next command still refreshes and lists the tools ({outcome.Next})", outcome.Next == "directory_list,file_read");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RecoverWhenTheIssuerForgetsTheClientOrTheServerMoves()
        {
            When.A<McpCommandScenario>("forgets a client the issuer no longer knows, and never sends the refresh token to another issuer", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };

                    // The issuer forgets the client: a refresh says so and the client is dropped, so the next login registers.
                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();
                    server.ForgetClients();
                    string refreshForgotten = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    bool droppedOnRefresh = store.Read(StandInMcpServer.Resource) is null;
                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();
                    int registrationsAfterRefresh = server.Registrations;

                    // The issuer forgets the client and the person runs login first: that sign-in fails, the client is dropped, and the next one registers.
                    server.ForgetClients();
                    McpCommand quick = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(1) };
                    string loginForgotten = Catch(() => quick.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    string relogin = Catch(() => command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    int registrationsAfterLogin = server.Registrations;

                    // The resource now names another issuer: nothing is sent there, and login registers afresh with it.
                    server.AuthorizationServer = "https://other.test";
                    string moved = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    int otherPosts = server.OtherTokenPosts;
                    server.AuthorizationServer = "https://id.test";
                    return new RecoveryOutcome(refreshForgotten, droppedOnRefresh, registrationsAfterRefresh, loginForgotten, relogin, registrationsAfterLogin, moved, otherPosts);
                })
                .TheTest
                .ShouldPass<RecoveryOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a refresh refused as invalid_client says the issuer no longer knows the client ({outcome.RefreshForgotten})", outcome.RefreshForgotten.Contains("no longer knows bam's client", StringComparison.Ordinal) && outcome.RefreshForgotten.Contains("bam mcp login", StringComparison.Ordinal));
                    because.ItsTrue("and the client is forgotten", outcome.DroppedOnRefresh);
                    because.ItsTrue($"so the next login registers again ({outcome.RegistrationsAfterRefresh})", outcome.RegistrationsAfterRefresh == 2);
                    because.ItsTrue($"a login that reuses a forgotten client fails and says login again registers afresh ({outcome.LoginForgotten})", outcome.LoginForgotten.Contains("registers afresh", StringComparison.Ordinal));
                    because.ItsTrue($"and the next login registers and signs in ({outcome.Relogin}, {outcome.RegistrationsAfterLogin})", outcome.Relogin.StartsWith("mcp:read", StringComparison.Ordinal) && outcome.RegistrationsAfterLogin == 3);
                    because.ItsTrue($"a moved issuer is refused before refreshing ({outcome.Moved})", outcome.Moved.Contains("now signs in with https://other.test", StringComparison.Ordinal));
                    because.ItsTrue($"and nothing reaches the other issuer's token endpoint ({outcome.OtherTokenPosts})", outcome.OtherTokenPosts == 0);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void UseAPreRegisteredClientAndPrintServerTextSafely()
        {
            When.A<McpCommandScenario>("signs in with a pre-registered client id, and prints the issuer and scope without escapes", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    server.PreRegister("operator-bam");
                    McpCredentialStore store = new McpCredentialStore(root);
                    StringWriter output = new StringWriter();
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, output) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    command.LoginAsync(StandInMcpServer.Resource, null, "operator-bam").GetAwaiter().GetResult();
                    string savedClient = store.Read(StandInMcpServer.Resource)?.ClientId ?? "none";
                    string tools = Catch(() => string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name)));

                    StandInMcpServer hostile = new StandInMcpServer(TimeProvider.System) { AuthorizationServer = "https://id.test/x\u001b[2K\rwhoiam", ScopeSuffix = "\u001b]52;c;cHduZWQ=\u0007" };
                    StringWriter hostileOutput = new StringWriter();
                    McpCommand hostileCommand = new McpCommand(hostile, new StandInBrowser(hostile), TimeProvider.System, new McpCredentialStore(TempRoot()), hostileOutput) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    string hostileLogin = Catch(() => hostileCommand.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    return new PreRegisteredOutcome(server.Registrations, savedClient, tools, output.ToString(), hostileOutput.ToString(), hostileLogin.StartsWith("mcp:read", StringComparison.Ordinal));
                })
                .TheTest
                .ShouldPass<PreRegisteredOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a given client id isn't registered again ({outcome.Registrations})", outcome.Registrations == 0);
                    because.ItsTrue($"it's the client saved ({outcome.SavedClient})", outcome.SavedClient == "operator-bam");
                    because.ItsTrue($"and later commands use it ({outcome.Tools})", outcome.Tools == "directory_list,file_read");
                    because.ItsTrue("login says which client it used", outcome.Output.Contains("Using client operator-bam", StringComparison.Ordinal));
                    because.ItsTrue("the hostile server's sign-in went all the way through", outcome.HostileSignedIn && outcome.HostileOutput.Contains("signs in with", StringComparison.Ordinal) && outcome.HostileOutput.Contains("Signed in to", StringComparison.Ordinal));
                    because.ItsTrue($"a hostile issuer and scope print without control characters ({outcome.HostileOutput.Replace("\u001b", "<ESC>").Replace("\u0007", "<BEL>")})", !outcome.HostileOutput.Replace(Environment.NewLine, "\n").Any(c => c == '\u001b' || c == '\u0007' || c == '\r'));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepAWorkingSignInWhenARepeatLoginFailsAndNeverReplaceAGivenClient()
        {
            When.A<McpCommandScenario>("keeps a working sign-in when a repeat login is declined or abandoned, and never swaps a --clientId client for a registered one", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();

                    McpCommand denying = new McpCommand(server, new StandInBrowser(server) { Deny = true }, TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    string declined = Catch(() => denying.LoginAsync(StandInMcpServer.Resource, "mcp:read mcp:write").GetAwaiter().GetResult());
                    string afterDeclined = Catch(() => string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name)));

                    StringWriter closingOutput = new StringWriter();
                    McpCommand closing = new McpCommand(server, new StandInBrowser(server) { Closes = true }, TimeProvider.System, store, closingOutput) { SignInTimeout = TimeSpan.FromSeconds(1) };
                    string closed = Catch(() => closing.LoginAsync(StandInMcpServer.Resource, "mcp:read mcp:write").GetAwaiter().GetResult());
                    string afterClosed = Catch(() => string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name)));
                    int registrations = server.Registrations;

                    // With no refresh token to try, a declined login still keeps the client: the server's answer shows it knows it.
                    server.RevokeRefreshTokens();
                    Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    Catch(() => denying.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    bool clientKeptAfterDecline = store.Read(StandInMcpServer.Resource) is not null;

                    // A client given with --clientId: failed logins without it keep it, and a plain login reuses it.
                    string givenRoot = TempRoot();
                    StandInMcpServer operated = new StandInMcpServer(TimeProvider.System);
                    operated.PreRegister("operator-bam");
                    McpCredentialStore givenStore = new McpCredentialStore(givenRoot);
                    new McpCommand(operated, new StandInBrowser(operated), TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) }
                        .LoginAsync(StandInMcpServer.Resource, null, "operator-bam").GetAwaiter().GetResult();
                    Catch(() => new McpCommand(operated, new StandInBrowser(operated) { Deny = true }, TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    Catch(() => new McpCommand(operated, new StandInBrowser(operated) { Closes = true }, TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(1) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    operated.RevokeRefreshTokens();
                    Catch(() => new McpCommand(operated, new StandInBrowser(operated), TimeProvider.System, givenStore, new StringWriter()).ToolsAsync(null).GetAwaiter().GetResult());
                    Catch(() => new McpCommand(operated, new StandInBrowser(operated) { Closes = true }, TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(1) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    string plainLogin = Catch(() => new McpCommand(operated, new StandInBrowser(operated), TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    string givenClient = givenStore.Read(StandInMcpServer.Resource)?.ClientId ?? "none";
                    operated.AuthorizationServer = "https://other.test";
                    string movedGiven = Catch(() => new McpCommand(operated, new StandInBrowser(operated), TimeProvider.System, givenStore, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    string duplicate = Catch(() => McpCommand.ParseToolArguments("{\"a\":1,\"a\":2}"));
                    return new RepeatLoginOutcome(declined, afterDeclined, closed, closingOutput.ToString(), afterClosed, registrations, clientKeptAfterDecline, plainLogin, operated.Registrations, givenClient, movedGiven, duplicate);
                })
                .TheTest
                .ShouldPass<RepeatLoginOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a declined login says so, without the registers-afresh hint ({outcome.Declined})", outcome.Declined.Contains("access_denied", StringComparison.Ordinal) && !outcome.Declined.Contains("registers afresh", StringComparison.Ordinal));
                    because.ItsTrue($"and the earlier sign-in still works ({outcome.AfterDeclined})", outcome.AfterDeclined == "directory_list,file_read");
                    because.ItsTrue($"an abandoned login times out ({outcome.Closed})", outcome.Closed.Contains("didn't come back", StringComparison.Ordinal));
                    because.ItsTrue("and says the earlier sign-in is kept", outcome.ClosedOutput.Contains("still works and is kept", StringComparison.Ordinal));
                    because.ItsTrue($"so tools still work ({outcome.AfterClosed})", outcome.AfterClosed == "directory_list,file_read");
                    because.ItsTrue($"and nothing registered again ({outcome.Registrations})", outcome.Registrations == 1);
                    because.ItsTrue("with no refresh token, a declined login still keeps the client", outcome.ClientKeptAfterDecline);
                    because.ItsTrue($"a plain login after failed ones reuses the given client ({outcome.PlainLogin}, {outcome.GivenRegistrations}, {outcome.GivenClient})", outcome.PlainLogin.StartsWith("mcp:read", StringComparison.Ordinal) && outcome.GivenRegistrations == 0 && outcome.GivenClient == "operator-bam");
                    because.ItsTrue($"a given client for a moved issuer asks for --clientId again rather than registering ({outcome.MovedGiven})", outcome.MovedGiven.Contains("--clientId again", StringComparison.Ordinal) && outcome.MovedGiven.Contains($"bam mcp logout --server={StandInMcpServer.Resource}", StringComparison.Ordinal));
                    because.ItsTrue($"JSON --args naming an argument twice is refused ({outcome.Duplicate})", outcome.Duplicate == "--args names an argument twice.");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepAGivenClientTheIssuerForgotAndSaveANewOneOnlyAfterItSignsIn()
        {
            When.A<McpCommandScenario>("keeps a --clientId client the issuer forgot, and saves a newly given client only once its sign-in succeeds", (scenario) =>
                {
                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCredentialStore store = new McpCredentialStore(root);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    command.LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult();

                    // A mistyped --clientId: the sign-in page doesn't know it and never comes back.
                    McpCommand quick = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(1) };
                    string typo = Catch(() => quick.LoginAsync(StandInMcpServer.Resource, null, "operator-bma").GetAwaiter().GetResult());
                    string afterTypo = Catch(() => string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name)));
                    string clientAfterTypo = store.Read(StandInMcpServer.Resource)?.ClientId ?? "none";

                    // A given client the issuer later forgets is kept, with only its sign-in ended.
                    server.PreRegister("operator-bam");
                    command.LoginAsync(StandInMcpServer.Resource, null, "operator-bam").GetAwaiter().GetResult();
                    server.ForgetClients();
                    string forgotten = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    McpCredentials? kept = store.Read(StandInMcpServer.Resource);
                    string keptClient = kept?.ClientId ?? "none";
                    bool tokenCleared = kept is not null && kept.RefreshToken is null;
                    kept?.Key.Dispose();
                    return new GivenClientOutcome(typo, afterTypo, clientAfterTypo, forgotten, keptClient, tokenCleared);
                })
                .TheTest
                .ShouldPass<GivenClientOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a login with an unknown --clientId fails ({outcome.Typo})", outcome.Typo.Contains("didn't come back", StringComparison.Ordinal));
                    because.ItsTrue($"and the earlier sign-in still works ({outcome.AfterTypo})", outcome.AfterTypo == "directory_list,file_read");
                    because.ItsTrue($"and the mistyped id isn't saved ({outcome.ClientAfterTypo})", outcome.ClientAfterTypo == "dyn_1");
                    because.ItsTrue($"a forgotten --clientId client asks for a new id or logout ({outcome.Forgotten})", outcome.Forgotten.Contains("--clientId=<id>", StringComparison.Ordinal) && outcome.Forgotten.Contains($"bam mcp logout --server={StandInMcpServer.Resource}", StringComparison.Ordinal));
                    because.ItsTrue($"and the client is kept ({outcome.KeptClient})", outcome.KeptClient == "operator-bam");
                    because.ItsTrue("with its refresh token cleared", outcome.TokenCleared);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintEveryToolAnswerAndSayWhatToDoForAForgottenGivenClient()
        {
            When.A<McpCommandScenario>("prints empty, error, non-text and brace-holding answers as they are, and names --clientId when a given client's sign-in has ended (bamtk#541)", (scenario) =>
                {
                    StringWriter printed = new StringWriter();
                    McpCommand writer = new McpCommand(new StandInMcpServer(TimeProvider.System), new StandInBrowser(new StandInMcpServer(TimeProvider.System)), TimeProvider.System, new McpCredentialStore(TempRoot()), printed);
                    writer.WriteResult(new McpToolResult(false, new List<McpContent>()));
                    writer.WriteResult(new McpToolResult(false, new List<McpContent> { new McpContent("text", "") }));
                    writer.WriteResult(new McpToolResult(true, new List<McpContent> { new McpContent("text", "  ") }));
                    writer.WriteResult(new McpToolResult(false, new List<McpContent> { new McpContent("text", "{\"a\":1} {0} {x}"), new McpContent("image", null) }));
                    string answers = printed.ToString().Replace(Environment.NewLine, "\n", StringComparison.Ordinal);

                    string root = TempRoot();
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    server.PreRegister("operator-bam");
                    McpCredentialStore store = new McpCredentialStore(root);
                    StringWriter callOutput = new StringWriter();
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, callOutput) { SignInTimeout = TimeSpan.FromSeconds(20) };
                    command.LoginAsync(StandInMcpServer.Resource, null, "operator-bam").GetAwaiter().GetResult();
                    command.CallAsync(null, "directory_list", McpCommand.SplitArguments("path=notes")).GetAwaiter().GetResult();
                    server.ForgetClients();
                    Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    string notSignedIn = Catch(() => command.ToolsAsync(null).GetAwaiter().GetResult());
                    string timedOut = Catch(() => new McpCommand(server, new StandInBrowser(server) { Closes = true }, TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(1) }
                        .LoginAsync(StandInMcpServer.Resource, null).GetAwaiter().GetResult());
                    string kept = store.Read(StandInMcpServer.Resource)?.ClientId ?? "none";
                    return new AnswerOutcome(answers, callOutput.ToString(), notSignedIn, timedOut, kept);
                })
                .TheTest
                .ShouldPass<AnswerOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"no content, or only blank text, says the tool returned none ({outcome.Answers})", outcome.Answers.StartsWith("(The tool returned no visible text.)\n(The tool returned no visible text.)\n", StringComparison.Ordinal));
                    because.ItsTrue("a blank error says so", outcome.Answers.Contains("\n(The tool reported an error with no visible text.)\n", StringComparison.Ordinal));
                    because.ItsTrue("braces print as they are, never as a format", outcome.Answers.Contains("\n{\"a\":1} {0} {x}\n", StringComparison.Ordinal));
                    because.ItsTrue("content that isn't text names its type", outcome.Answers.EndsWith("(image content)\n", StringComparison.Ordinal));
                    because.ItsTrue($"the call says it shows the approval link and waits, and how to stop ({outcome.CallOutput})", outcome.CallOutput.Contains("bam shows the approval link and waits until the call is approved, refused or times out", StringComparison.Ordinal)
                        && outcome.CallOutput.Contains("Ctrl+C stops waiting and cancels the approval", StringComparison.Ordinal) && !outcome.CallOutput.Contains("for up to 5 minutes", StringComparison.Ordinal));
                    because.ItsTrue($"after a given client's sign-in ends, tools names --clientId and logout ({outcome.NotSignedIn})", outcome.NotSignedIn.Contains("operator-bam", StringComparison.Ordinal) && outcome.NotSignedIn.Contains("--clientId=<new id>", StringComparison.Ordinal) && outcome.NotSignedIn.Contains($"bam mcp logout --server={StandInMcpServer.Resource}", StringComparison.Ordinal));
                    because.ItsTrue($"a login that times out with it says the same ({outcome.TimedOut})", outcome.TimedOut.Contains("didn't come back", StringComparison.Ordinal) && outcome.TimedOut.Contains("--clientId=<id>", StringComparison.Ordinal) && outcome.TimedOut.Contains($"bam mcp logout --server={StandInMcpServer.Resource}", StringComparison.Ordinal));
                    because.ItsTrue($"and the given client is still kept ({outcome.Kept})", outcome.Kept == "operator-bam");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RunOneCommandAtATimePerServerAndPrintToolTextSafely()
        {
            When.A<McpCommandScenario>("waits for another command holding the server's sign-in, gives up after the limit, and strips escapes from tool text", (scenario) =>
                {
                    McpCredentialStore store = new McpCredentialStore(TempRoot());
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System);
                    McpCommand command = new McpCommand(server, new StandInBrowser(server), TimeProvider.System, store, new StringWriter()) { LockTimeout = TimeSpan.FromMilliseconds(300) };
                    string blocked;
                    using (store.LockAsync(StandInMcpServer.Resource, TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult())
                    {
                        blocked = Catch(() => command.ToolsAsync(StandInMcpServer.Resource).GetAwaiter().GetResult());
                    }

                    string afterRelease = Catch(() => command.ToolsAsync(StandInMcpServer.Resource).GetAwaiter().GetResult());
                    string printed = McpCommand.PrintableToolText("line one\u001b]0;owned\u0007\r\n\tline\u202Etwo");
                    return new LockOutcome(blocked, afterRelease, printed);
                })
                .TheTest
                .ShouldPass<LockOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a second command for the same server waits, then says why ({outcome.Blocked})", outcome.Blocked.Contains("still using the sign-in", StringComparison.Ordinal));
                    because.ItsTrue($"and once the lock is let go it runs ({outcome.AfterRelease})", outcome.AfterRelease.Contains("aren't signed in", StringComparison.Ordinal));
                    because.ItsTrue($"tool text keeps its lines and tabs but not escapes ({outcome.Printed})", outcome.Printed == "line one]0;owned\n\tlinetwo");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest]
        public void ReadServersAndArguments()
        {
            When.A<McpCommandScenario>("accepts https MCP URLs (http on loopback) and splits ;-separated arguments", (scenario) =>
                {
                    Dictionary<string, string> servers = new Dictionary<string, string>();
                    foreach (string value in new[] { "https://dev.bambot.net/mcp", "http://127.0.0.1:5000/mcp", "http://dev.bambot.net/mcp", "https://u:p@dev.bambot.net/mcp", "https://dev.bambot.net/mcp?x=1", "dev.bambot.net/mcp", " " })
                    {
                        servers[value] = Catch(() => McpCommand.ParseServer(value)?.ToString() ?? "null");
                    }

                    string split = string.Join("|", McpCommand.SplitArguments(" path=notes ; depth=2;;filter={\"ext\":\"md\"} "));
                    McpCredentialStore store = new McpCredentialStore(TempRoot());
                    string folder = Path.GetFileName(store.FolderFor(new Uri("https://dev.bambot.net:8443/a/mcp")));
                    string loopbackV6 = Path.GetFileName(store.FolderFor(new Uri("http://[::1]:5000/mcp")));
                    bool alikeApart = store.FolderFor(new Uri("https://h.test/a/mcp")) != store.FolderFor(new Uri("https://h.test/a_mcp"));
                    string json = McpCommand.ParseToolArguments("{\"content\":\" int x; \",\"n\":2}").ToJsonString();
                    string pairs = McpCommand.ParseToolArguments("path=notes;depth=2").ToJsonString();
                    string badJson = Catch(() => McpCommand.ParseToolArguments("{not json"));
                    string noName = Catch(() => McpCommand.ParseToolArguments("=x"));
                    return new ParseOutcome(servers, split, folder, loopbackV6, alikeApart, json, pairs, badJson, noName);
                })
                .TheTest
                .ShouldPass<ParseOutcome>((because, outcome) =>
                {
                    because.ItsTrue("an https URL is accepted", outcome.Servers["https://dev.bambot.net/mcp"] == "https://dev.bambot.net/mcp");
                    because.ItsTrue("http on loopback is accepted", outcome.Servers["http://127.0.0.1:5000/mcp"] == "http://127.0.0.1:5000/mcp");
                    because.ItsTrue("plain http elsewhere is refused", outcome.Servers["http://dev.bambot.net/mcp"].Contains("isn't an https URL", StringComparison.Ordinal));
                    because.ItsTrue("user info is refused", outcome.Servers["https://u:p@dev.bambot.net/mcp"].Contains("isn't an https URL", StringComparison.Ordinal));
                    because.ItsTrue("a query is refused", outcome.Servers["https://dev.bambot.net/mcp?x=1"].Contains("isn't an https URL", StringComparison.Ordinal));
                    because.ItsTrue("a bare host is refused", outcome.Servers["dev.bambot.net/mcp"].Contains("isn't an https URL", StringComparison.Ordinal));
                    because.ItsTrue($"a blank --server= is refused, not read as the default ({outcome.Servers[" "]})", outcome.Servers[" "].Contains("isn't an https URL", StringComparison.Ordinal));
                    because.ItsTrue($"arguments split on ; and trim ({outcome.Split})", outcome.Split == "path=notes|depth=2|filter={\"ext\":\"md\"}");
                    because.ItsTrue($"a server's folder names its host, port and path, then a hash ({outcome.Folder})", outcome.Folder.StartsWith("dev.bambot.net_8443_a_mcp-", StringComparison.Ordinal) && outcome.Folder.Length == "dev.bambot.net_8443_a_mcp-".Length + 8);
                    because.ItsTrue($"an IPv6 loopback folder has only safe characters ({outcome.LoopbackV6})", outcome.LoopbackV6.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_'));
                    because.ItsTrue("servers whose names read alike get different folders", outcome.AlikeApart);
                    because.ItsTrue($"--args as a JSON object is sent exactly, ; and spaces kept ({outcome.Json})", outcome.Json == "{\"content\":\" int x; \",\"n\":2}");
                    because.ItsTrue($"name=value pairs still work ({outcome.Pairs})", outcome.Pairs == "{\"path\":\"notes\",\"depth\":2}");
                    because.ItsTrue($"a value starting with {{ that isn't JSON is refused ({outcome.BadJson})", outcome.BadJson.StartsWith("--args starts with { but isn't a JSON object", StringComparison.Ordinal));
                    because.ItsTrue($"a pair with no name is refused ({outcome.NoName})", outcome.NoName.Contains("isn't name=value", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ShowTheApprovalLinkOnceAndFinishByItself()
        {
            When.A<McpCommandScenario>("shows and opens the approval link once, waits through state-only rounds, and prints the result once (bamtk#560)", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalStateOnlyRounds = 4, ApprovalLinkEveryRound = true };
                    StringWriter output = new StringWriter();
                    StandInBrowser browser = new StandInBrowser(server);
                    McpCommand command = SignedIn(server, browser, output);
                    McpToolCallOutcome outcome = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("{\"path\":\"demo.txt\",\"content\":\"hi\"}")).GetAwaiter().GetResult();
                    command.WriteResult(outcome.Result);
                    string printed = output.ToString();
                    return new ApprovalOutcome(printed, browser.ApprovalPages.ToList(), outcome.Ending.ToString(), outcome.Rounds, server.ApprovalRuns,
                        server.ApprovalCalls.Skip(1).All(call => call["requestState"]?.GetValue<string>() == server.ApprovalState), string.Join(",", server.McpMethods.Distinct()), server.SessionsClosed,
                        McpMenuContainer.Refusal("file_write", outcome.Ending));
                })
                .TheTest
                .ShouldPass<ApprovalOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the link is printed once, though every round sent it ({outcome.Printed})", Count(outcome.Printed, "If no browser opens, go to: https://mcp.test/approvals/a-1") == 1);
                    because.ItsTrue($"and opened once ({string.Join(",", outcome.Opened)})", outcome.Opened.Count == 1 && outcome.Opened[0] == "https://mcp.test/approvals/a-1");
                    because.ItsTrue("the server's message prints without escape sequences or direction overrides", !outcome.Printed.Contains('\u001b') && !outcome.Printed.Contains('\u0007') && !outcome.Printed.Contains('\u202E') && outcome.Printed.Contains("Approve or deny: file_write", StringComparison.Ordinal));
                    because.ItsTrue($"every retry sent the state exactly as received", outcome.StateKept);
                    because.ItsTrue($"it took six rounds ({outcome.Rounds}) and ran once ({outcome.Runs})", outcome.Rounds == 6 && outcome.Runs == 1);
                    because.ItsTrue($"the result prints once ({outcome.Ending})", outcome.Ending == nameof(McpCallEnding.Ran) && Count(outcome.Printed, "wrote demo.txt") == 1);
                    because.ItsTrue($"it spoke 2026-07-28 with no session ({outcome.Methods}, {outcome.SessionsClosed} closed)", outcome.Methods.StartsWith("server/discover", StringComparison.Ordinal) && !outcome.Methods.Contains("initialize", StringComparison.Ordinal) && outcome.SessionsClosed == 0);
                    because.ItsTrue("no still-waiting line for a quick approval", !outcome.Printed.Contains("Still waiting", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintEachEndingOnceAndFailTheCommand()
        {
            When.A<McpCommandScenario>("prints denied, declined, timed out, restarted, already ran and sign-in ended once each, as refusals, and never calls again", (scenario) =>
                {
                    Dictionary<string, string> endings = new Dictionary<string, string>
                    {
                        ["'file_write' didn't run: it was denied. Nothing ran."] = nameof(McpCallEnding.Denied),
                        ["'file_write' didn't run: it was declined in your client. Nothing ran."] = nameof(McpCallEnding.Declined),
                        ["'file_write' didn't run: nobody answered in time. Nothing ran."] = nameof(McpCallEnding.TimedOut),
                        ["'file_write' didn't run: bambot stopped before it was answered. Nothing ran."] = nameof(McpCallEnding.Restarted),
                        ["This approved call to 'file_write' already ran. Call again to ask for a new approval."] = nameof(McpCallEnding.AlreadyRan),
                        ["Your sign-in ended before 'file_write' ran. Nothing ran; sign in again and call with the same arguments."] = nameof(McpCallEnding.SignInEnded),
                        ["Access to the path is denied."] = nameof(McpCallEnding.Failed),
                        ["The tool timed out or was cancelled from inside"] = nameof(McpCallEnding.Failed)
                    };
                    List<EndingLine> lines = new List<EndingLine>();
                    foreach (KeyValuePair<string, string> ending in endings)
                    {
                        StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalStateOnlyRounds = 1, ApprovalEnding = ending.Key };
                        StringWriter output = new StringWriter();
                        McpCommand command = SignedIn(server, new StandInBrowser(server), output);
                        McpToolCallOutcome outcome = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt")).GetAwaiter().GetResult();
                        command.WriteResult(outcome.Result);
                        lines.Add(new EndingLine(ending.Value, outcome.Ending.ToString(), outcome.IsRefused, Count(output.ToString(), ending.Key), server.ApprovalCalls.Count, server.ApprovalRuns, McpMenuContainer.Refusal("file_write", outcome.Ending)));
                    }

                    return new EndingsPrinted(lines);
                })
                .TheTest
                .ShouldPass<EndingsPrinted>((because, outcome) =>
                {
                    foreach (EndingLine line in outcome.Lines)
                    {
                        because.ItsTrue($"{line.Expected} is read as {line.Read}", line.Read == line.Expected);
                        because.ItsTrue($"{line.Expected} fails the command ({line.Refusal})", line.Refused && line.Refusal.Contains(line.Expected == nameof(McpCallEnding.Failed) ? "reported an error" : "ended without running it this time", StringComparison.Ordinal));
                        because.ItsTrue($"{line.Expected} prints once ({line.Printed})", line.Printed == 1);
                        because.ItsTrue($"{line.Expected} sends nothing after its ending ({line.Posts} posts) and runs nothing", line.Posts == 3 && line.Runs == 0);
                    }
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RefuseAnApprovalLinkOffTheServersHost()
        {
            When.A<McpCommandScenario>("neither opens nor prints a link that isn't https on the MCP server's host, and stops", (scenario) =>
                {
                    List<BadLinkLine> lines = new List<BadLinkLine>();
                    foreach (string link in new[] { "http://mcp.test/approvals/a-1", "https://evil.test/approvals/a-1", "https://mcp.test.evil.test/approvals/a-1" })
                    {
                        foreach (bool latest in new[] { true, false })
                        {
                            StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = latest, ApprovalLink = link };
                            StringWriter output = new StringWriter();
                            StandInBrowser browser = new StandInBrowser(server);
                            McpCommand command = SignedIn(server, browser, output);
                            string error = Catch(() => command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt")).GetAwaiter().GetResult());
                            lines.Add(new BadLinkLine(link + (latest ? " 2026-07-28" : " 2025-11-25"), browser.ApprovalPages.Count, output.ToString().Contains(link, StringComparison.Ordinal) || error.Contains(link, StringComparison.Ordinal), error, server.ApprovalRuns));
                        }
                    }

                    return new BadLinks(lines);
                })
                .TheTest
                .ShouldPass<BadLinks>((because, outcome) =>
                {
                    foreach (BadLinkLine line in outcome.Lines)
                    {
                        because.ItsTrue($"{line.Link} isn't opened", line.Opened == 0);
                        because.ItsTrue($"{line.Link} isn't printed", !line.Printed);
                        because.ItsTrue($"{line.Link} stops the call with a reason ({line.Error})", line.Error.Contains("isn't an https link on its own host", StringComparison.Ordinal));
                        because.ItsTrue($"{line.Link} runs nothing", line.Runs == 0);
                    }
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void CancelTheApprovalOnceWhenStopped()
        {
            When.A<McpCommandScenario>("sends cancel once, says so, and stops when the person presses Ctrl+C during the wait", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalStateOnlyRounds = -1, ApprovalHold = TimeSpan.FromMilliseconds(200) };
                    StringWriter output = new StringWriter();
                    McpCommand command = SignedIn(server, new StandInBrowser(server), output);
                    string thrown;
                    using (CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        thrown = Catch(() => command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt"), stop.Token).GetAwaiter().GetResult());
                    }

                    int cancels = server.ApprovalCalls.Count(call => call["inputResponses"]?["approval"]?["action"]?.GetValue<string>() == "cancel");
                    bool cancelKeptState = server.ApprovalCalls.Last()["requestState"]?.GetValue<string>() == server.ApprovalState;
                    return new CancelPrinted(thrown, output.ToString(), cancels, cancelKeptState, server.ApprovalRuns);
                })
                .TheTest
                .ShouldPass<CancelPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"the command stops as cancelled ({outcome.Thrown})", outcome.Thrown.Contains("cancel", StringComparison.OrdinalIgnoreCase));
                    because.ItsTrue($"it says it's cancelling, once ({outcome.Printed})", Count(outcome.Printed, "Stopping: asking the server to cancel the call.") == 1);
                    because.ItsTrue($"cancel is sent once ({outcome.Cancels}) with the state as received", outcome.Cancels == 1 && outcome.CancelKeptState);
                    because.ItsTrue("nothing ran", outcome.Runs == 0);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void NeverSayAStoppedCallDidntRunWhenItRanBeforeItsAnswerArrived()
        {
            When.A<McpCommandScenario>("Ctrl+C after the approved tool ran but before its answer arrived sends cancel once and says the tool may already have run", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalStateOnlyRounds = 1, ApprovalRunThenHold = true };
                    StringWriter output = new StringWriter();
                    McpCommand command = SignedIn(server, new StandInBrowser(server), output);
                    string thrown;
                    string stopped;
                    using (CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                    {
                        server.AfterApprovalRun = () => stop.Cancel();
                        try
                        {
                            McpToolCallOutcome outcome = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt"), stop.Token).GetAwaiter().GetResult();
                            thrown = "no exception: " + outcome.Ending;
                            stopped = string.Empty;
                        }
                        catch (OperationCanceledException ex)
                        {
                            // The same line the menu's catch prints for this exception.
                            thrown = ex.GetType().Name;
                            stopped = McpMenuContainer.Stopped("file_write");
                        }
                    }

                    int cancels = server.ApprovalCalls.Count(call => call["inputResponses"]?["approval"]?["action"]?.GetValue<string>() == "cancel");
                    return new RanThenStoppedPrinted(thrown, stopped, output.ToString(), cancels, server.CancelAnswers.ToList(), server.ApprovalRuns);
                })
                .TheTest
                .ShouldPass<RanThenStoppedPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"the command stops as cancelled ({outcome.Thrown})", outcome.Thrown == nameof(OperationCanceledException) || outcome.Thrown == nameof(TaskCanceledException));
                    because.ItsTrue($"it says the tool may already have run ({outcome.Stopped})", outcome.Stopped == "Stopped waiting. The call to file_write was cancelled, but it may already have run: the server decides. Check before calling it again.");
                    because.ItsTrue("and never that it wasn't run", !outcome.Stopped.Contains("wasn't run", StringComparison.Ordinal) && !outcome.Printed.Contains("wasn't run", StringComparison.Ordinal));
                    because.ItsTrue($"it says it's cancelling, once ({outcome.Printed})", Count(outcome.Printed, "Stopping: asking the server to cancel the call.") == 1);
                    because.ItsTrue($"cancel is sent once ({outcome.Cancels}), and the server answers that it already ran ({string.Join(" | ", outcome.CancelAnswers)})", outcome.Cancels == 1 && outcome.CancelAnswers.Count == 1 && outcome.CancelAnswers[0].Contains("already ran", StringComparison.Ordinal));
                    because.ItsTrue($"the tool ran once ({outcome.Runs})", outcome.Runs == 1);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void StopAHeldCallOnA20251125ServerWithoutCallingItAgain()
        {
            When.A<McpCommandScenario>("on a 2025-11-25 server, Ctrl+C stops the held call and sends notifications/cancelled for it, never a second tools/call", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = false, ApprovalHoldLegacyForever = true };
                    StringWriter output = new StringWriter();
                    McpCommand command = SignedIn(server, new StandInBrowser(server), output);
                    string thrown;
                    using (CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        thrown = Catch(() => command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt"), stop.Token).GetAwaiter().GetResult());
                    }

                    return new LegacyCancelPrinted(thrown, output.ToString(), server.ApprovalCallIds.ToList(), server.CancelledRequests.ToList(), string.Join(",", server.ElicitationAnswers), server.ApprovalRuns);
                })
                .TheTest
                .ShouldPass<LegacyCancelPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"the command stops as cancelled ({outcome.Thrown})", outcome.Thrown.Contains("cancel", StringComparison.OrdinalIgnoreCase));
                    because.ItsTrue($"it says it's cancelling, once ({outcome.Printed})", Count(outcome.Printed, "Stopping: asking the server to cancel the call.") == 1);
                    because.ItsTrue($"the tool is called exactly once ({outcome.CallIds.Count})", outcome.CallIds.Count == 1);
                    because.ItsTrue($"and the held call is named once by notifications/cancelled ({string.Join(",", outcome.Cancelled)})", outcome.Cancelled.Count == 1 && outcome.Cancelled[0] == outcome.CallIds[0]);
                    because.ItsTrue($"after the link was accepted ({outcome.Answers}), nothing ran", outcome.Answers == "accept" && outcome.Runs == 0);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SayAProductionCallWaitsForTheOwner()
        {
            When.A<McpCommandScenario>("shows no link for a production call and says it waits for the owner", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalProduction = true, ApprovalStateOnlyRounds = 3 };
                    StringWriter output = new StringWriter();
                    StandInBrowser browser = new StandInBrowser(server);
                    McpCommand command = SignedIn(server, browser, output);
                    McpToolCallOutcome outcome = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=prod.txt")).GetAwaiter().GetResult();
                    return new OwnerPrinted(output.ToString(), browser.ApprovalPages.Count, outcome.Ending.ToString());
                })
                .TheTest
                .ShouldPass<OwnerPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"it says once that the call waits for the owner ({outcome.Printed})", Count(outcome.Printed, "This call waits for the owner's approval") == 1);
                    because.ItsTrue("no link is printed or opened", outcome.Opened == 0 && !outcome.Printed.Contains("go to:", StringComparison.Ordinal));
                    because.ItsTrue($"the call ends when the owner answers ({outcome.Ending})", outcome.Ending == nameof(McpCallEnding.Ran));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void StopAHeldProductionCallOnA20251125ServerAndSaySo()
        {
            When.A<McpCommandScenario>("on a 2025-11-25 server, Ctrl+C on a production call held with no link says it's cancelling and sends notifications/cancelled for that call", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = false, ApprovalProduction = true, ApprovalHoldLegacyForever = true };
                    StringWriter output = new StringWriter();
                    McpCommand command = SignedIn(server, new StandInBrowser(server), output);
                    string thrown;
                    using (CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        thrown = Catch(() => command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=prod.txt"), stop.Token).GetAwaiter().GetResult());
                    }

                    return new LegacyCancelPrinted(thrown, output.ToString(), server.ApprovalCallIds.ToList(), server.CancelledRequests.ToList(), string.Join(",", server.ElicitationAnswers), server.ApprovalRuns);
                })
                .TheTest
                .ShouldPass<LegacyCancelPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"the command stops as cancelled ({outcome.Thrown})", outcome.Thrown.Contains("cancel", StringComparison.OrdinalIgnoreCase));
                    because.ItsTrue($"it says it's cancelling, once ({outcome.Printed})", Count(outcome.Printed, "Stopping: asking the server to cancel the call.") == 1);
                    because.ItsTrue($"the tool is called exactly once ({outcome.CallIds.Count})", outcome.CallIds.Count == 1);
                    because.ItsTrue($"and that call is named once by notifications/cancelled ({string.Join(",", outcome.Cancelled)})", outcome.Cancelled.Count == 1 && outcome.Cancelled[0] == outcome.CallIds[0]);
                    because.ItsTrue($"no link was answered ({outcome.Answers}) and nothing ran", outcome.Answers.Length == 0 && outcome.Runs == 0);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SayA20251125ProductionCallStillWaitsForTheOwner()
        {
            When.A<McpCommandScenario>("on a 2025-11-25 server, a production call whose hold ends with the server's waiting sentence ends as an owner wait, while an access-denied error is the tool's error", (scenario) =>
                {
                    const string waiting = "'file_write' is waiting for the owner's approval. Nothing has run; call again later with the same arguments.";
                    StandInMcpServer held = new StandInMcpServer(TimeProvider.System) { Latest = false, ApprovalProduction = true, ApprovalEnding = waiting };
                    StringWriter output = new StringWriter();
                    McpCommand command = SignedIn(held, new StandInBrowser(held), output);
                    McpToolCallOutcome owner = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=prod.txt")).GetAwaiter().GetResult();
                    command.WriteResult(owner.Result);

                    StandInMcpServer denied = new StandInMcpServer(TimeProvider.System) { Latest = false, ApprovalProduction = true, ApprovalEnding = "Access to the path is denied." };
                    McpCommand deniedCommand = SignedIn(denied, new StandInBrowser(denied), new StringWriter());
                    McpToolCallOutcome error = deniedCommand.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=prod.txt")).GetAwaiter().GetResult();
                    return new OlderOwnerPrinted(owner.Ending.ToString(), McpMenuContainer.Refusal("file_write", owner.Ending), Count(output.ToString(), waiting), held.ApprovalCalls.Count,
                        error.Ending.ToString(), McpMenuContainer.Refusal("file_write", error.Ending));
                })
                .TheTest
                .ShouldPass<OlderOwnerPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"the held production call ends as still waiting ({outcome.Ending})", outcome.Ending == nameof(McpCallEnding.StillWaiting));
                    because.ItsTrue($"and says so, not that the tool reported an error ({outcome.Refusal})", outcome.Refusal.Contains("ended without running it this time", StringComparison.Ordinal) && !outcome.Refusal.Contains("reported an error", StringComparison.Ordinal));
                    because.ItsTrue($"the server's sentence prints once ({outcome.Printed}) after one call ({outcome.Calls})", outcome.Printed == 1 && outcome.Calls == 1);
                    because.ItsTrue($"an access-denied error there is still the tool's error ({outcome.ErrorEnding}: {outcome.ErrorRefusal})", outcome.ErrorEnding == nameof(McpCallEnding.Failed) && outcome.ErrorRefusal.Contains("reported an error", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void WorkWithA20251125Server()
        {
            When.A<McpCommandScenario>("against a 2025-11-25 server: lists and calls tools in a session, and shows its elicitation/create link once", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = false };
                    StringWriter output = new StringWriter();
                    StandInBrowser browser = new StandInBrowser(server);
                    McpCommand command = SignedIn(server, browser, output);
                    string tools = string.Join(",", command.ToolsAsync(null).GetAwaiter().GetResult().Select(tool => tool.Name));
                    McpToolCallOutcome plain = command.RunCallAsync(null, "directory_list", McpCommand.ParseToolArguments("path=notes")).GetAwaiter().GetResult();
                    McpToolCallOutcome approved = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt")).GetAwaiter().GetResult();
                    command.WriteResult(approved.Result);
                    return new OlderPrinted(tools, plain.Result.Content.Single().Text, approved.Ending.ToString(), output.ToString(), browser.ApprovalPages.Count, string.Join(",", server.ElicitationAnswers), server.ApprovalRuns, server.SessionsClosed);
                })
                .TheTest
                .ShouldPass<OlderPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"tools are listed ({outcome.Tools})", outcome.Tools == "directory_list,file_read");
                    because.ItsTrue($"a plain call works ({outcome.Plain})", outcome.Plain == "directory_list notes");
                    because.ItsTrue($"the link is printed ({outcome.Printed}) and opened once ({outcome.Opened})", Count(outcome.Printed, "If no browser opens, go to: https://mcp.test/approvals/a-1") == 1 && outcome.Opened == 1);
                    because.ItsTrue($"the elicitation is answered accept ({outcome.Answers})", outcome.Answers == "accept");
                    because.ItsTrue($"the approved call runs once and prints ({outcome.Ending})", outcome.Ending == nameof(McpCallEnding.Ran) && outcome.Runs == 1 && Count(outcome.Printed, "wrote demo.txt") == 1);
                    because.ItsTrue($"each command closes its session ({outcome.SessionsClosed})", outcome.SessionsClosed == 3);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void BackOffWhenRateLimitedDuringTheWait()
        {
            When.A<McpCommandScenario>("says it's slowing down after a 429 during the wait and finishes the call, rather than calling it a denial", (scenario) =>
                {
                    StandInMcpServer server = new StandInMcpServer(TimeProvider.System) { Latest = true, ApprovalStateOnlyRounds = 2 };
                    server.ApprovalTooManyOn.Add(3);
                    StringWriter output = new StringWriter();
                    List<TimeSpan> delays = new List<TimeSpan>();
                    McpCommand command = SignedIn(server, new StandInBrowser(server), output, (delay, token) => { delays.Add(delay); return Task.CompletedTask; });
                    McpToolCallOutcome outcome = command.RunCallAsync(null, "file_write", McpCommand.ParseToolArguments("path=demo.txt")).GetAwaiter().GetResult();
                    return new BackOffPrinted(output.ToString(), delays.Count(delay => delay == TimeSpan.FromSeconds(1)), outcome.Ending.ToString(), server.ApprovalRuns);
                })
                .TheTest
                .ShouldPass<BackOffPrinted>((because, outcome) =>
                {
                    because.ItsTrue($"it says it's slowing down, once ({outcome.Printed})", Count(outcome.Printed, "The server asked bam to slow down; trying again in 1 seconds. The approval is still waiting.") == 1);
                    because.ItsTrue($"it waited Retry-After ({outcome.RetryAfterWaits})", outcome.RetryAfterWaits >= 1);
                    because.ItsTrue($"and the call still ran, once ({outcome.Ending})", outcome.Ending == nameof(McpCallEnding.Ran) && outcome.Runs == 1);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static McpCommand SignedIn(StandInMcpServer server, StandInBrowser browser, StringWriter output, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            string root = TempRoot();
            McpCredentialStore store = new McpCredentialStore(root);
            new McpCommand(server, browser, TimeProvider.System, store, new StringWriter()) { SignInTimeout = TimeSpan.FromSeconds(20) }.LoginAsync(StandInMcpServer.Resource, "mcp:read mcp:write").GetAwaiter().GetResult();
            return new McpCommand(server, browser, TimeProvider.System, store, output) { RoundDelay = delay ?? ((wait, token) => Task.CompletedTask) };
        }

        private static int Count(string text, string part)
        {
            int count = 0;
            for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            {
                count++;
            }

            return count;
        }

        private static string TempRoot()
        {
            // The folders hold test keys: clear out any an earlier run left behind, then make a fresh one.
            string parent = Path.Combine(Path.GetTempPath(), "bam-mcp-tests");
            if (Directory.Exists(parent))
            {
                foreach (string stale in Directory.GetDirectories(parent).Where(path => Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1)))
                {
                    try
                    {
                        Directory.Delete(stale, true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }

            string root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static string Catch(Func<object> action)
        {
            try
            {
                return action().ToString() ?? string.Empty;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public sealed class McpCommandScenario
        {
        }

        private sealed record SignInOutcome(string Granted, string Requested, int Registrations, int Refreshes, string Tools, string? CallText, string? DefaultServer,
            bool AccessTokenSaved, bool RefreshSaved, bool SecretPrinted, string? SecondScope, int SessionsClosed);

        private sealed record EndedOutcome(string NoServer, string NotSignedIn, string Ended, string AfterEnded, string LoggedOut, bool FolderGone, string SecondLogout, bool DefaultCleared);

        private sealed record RotationOutcome(string Call, int RefreshesDuringCall, bool SavedIsLatest, string Next);

        private sealed record LockOutcome(string Blocked, string AfterRelease, string Printed);

        private sealed record ParseOutcome(Dictionary<string, string> Servers, string Split, string Folder, string LoopbackV6, bool AlikeApart, string Json, string Pairs, string BadJson, string NoName);

        private sealed record RecoveryOutcome(string RefreshForgotten, bool DroppedOnRefresh, int RegistrationsAfterRefresh, string LoginForgotten, string Relogin, int RegistrationsAfterLogin, string Moved, int OtherTokenPosts);

        private sealed record RepeatLoginOutcome(string Declined, string AfterDeclined, string Closed, string ClosedOutput, string AfterClosed, int Registrations, bool ClientKeptAfterDecline, string PlainLogin, int GivenRegistrations, string GivenClient, string MovedGiven, string Duplicate);

        private sealed record AnswerOutcome(string Answers, string CallOutput, string NotSignedIn, string TimedOut, string Kept);

        private sealed record GivenClientOutcome(string Typo, string AfterTypo, string ClientAfterTypo, string Forgotten, string KeptClient, bool TokenCleared);

        private sealed record ApprovalOutcome(string Printed, List<string> Opened, string Ending, int Rounds, int Runs, bool StateKept, string Methods, int SessionsClosed, string Refusal);

        private sealed record EndingLine(string Expected, string Read, bool Refused, int Printed, int Posts, int Runs, string Refusal);

        private sealed record EndingsPrinted(List<EndingLine> Lines);

        private sealed record BadLinkLine(string Link, int Opened, bool Printed, string Error, int Runs);

        private sealed record BadLinks(List<BadLinkLine> Lines);

        private sealed record CancelPrinted(string Thrown, string Printed, int Cancels, bool CancelKeptState, int Runs);

        private sealed record RanThenStoppedPrinted(string Thrown, string Stopped, string Printed, int Cancels, List<string> CancelAnswers, int Runs);

        private sealed record OlderOwnerPrinted(string Ending, string Refusal, int Printed, int Calls, string ErrorEnding, string ErrorRefusal);

        private sealed record LegacyCancelPrinted(string Thrown, string Printed, List<int> CallIds, List<int> Cancelled, string Answers, int Runs);

        private sealed record OwnerPrinted(string Printed, int Opened, string Ending);

        private sealed record OlderPrinted(string Tools, string? Plain, string Ending, string Printed, int Opened, string Answers, int Runs, int SessionsClosed);

        private sealed record BackOffPrinted(string Printed, int RetryAfterWaits, string Ending, int Runs);

        private sealed record PreRegisteredOutcome(int Registrations, string SavedClient, string Tools, string Output, string HostileOutput, bool HostileSignedIn);
    }
}
