using Bam.Console;
using Bam.DependencyInjection;
using Bam.Protocol.Client.Mcp;
using Bam.Protocol.Client.Oauth;

namespace Bam.Mcp
{
    /// <summary>
    /// The <c>mcp</c> menu: sign in to an MCP server that wants DPoP-bound tokens (bambot's <c>/mcp</c>), list its tools,
    /// call one, and sign out.  Each command delegates to <see cref="McpCommand"/>; a failure throws, and the CLI reports
    /// its message and exits non-zero.
    /// </summary>
    [ConsoleMenu("mcp", Description = "Sign in to an MCP server such as bambot's and call its tools")]
    public class McpMenuContainer : ConsoleMenuContainer
    {
        /// <summary>Makes the menu.</summary>
        /// <param name="serviceRegistry">The registry.</param>
        public McpMenuContainer(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        /// <inheritdoc />
        public override ServiceRegistry Configure(ServiceRegistry serviceRegistry)
        {
            return serviceRegistry;
        }

        /// <summary>
        /// <c>bam mcp login --server=https://dev.bambot.net/mcp [--scope="mcp:read mcp:write"] [--clientId=...]</c>: opens the
        /// browser to sign in and keeps the sign-in for later commands.
        /// </summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <param name="scope">The scopes to ask for, space-separated; <c>mcp:read</c> when left out.</param>
        /// <param name="clientId">A client id the authorization server registered ahead of time; left out, bam registers itself.</param>
        [ConsoleCommand("login", "Sign in to an MCP server in your browser: --server=<https url> [--scope=\"mcp:read mcp:write\"] [--clientId=<pre-registered client id>]")]
        public void Login(string server, string? scope, string? clientId)
        {
            Uri target = McpCommand.ParseServer(server) ?? throw new ArgumentException("Name the server: --server=https://dev.bambot.net/mcp");
            Command().LoginAsync(target, scope, clientId).GetAwaiter().GetResult();
        }

        /// <summary><c>bam mcp tools [--server=...]</c>: lists the tools the server offers you.</summary>
        /// <param name="server">The server, or the last one signed in to.</param>
        [ConsoleCommand("tools", "List an MCP server's tools: [--server=<https url>]")]
        public void Tools(string? server)
        {
            IReadOnlyList<McpTool> tools = Command().ToolsAsync(McpCommand.ParseServer(server)).GetAwaiter().GetResult();
            if (tools.Count == 0)
            {
                Message.PrintLine("The server offers you no tools.");
                return;
            }

            foreach (McpTool tool in tools)
            {
                Message.PrintLine("{0}  {1}", ServerText.Printable(tool.Name), ServerText.Printable(tool.Description));
            }
        }

        /// <summary>
        /// <c>bam mcp call --tool=directory_list [--args="path=notes;depth=2"] [--server=...]</c>: calls a tool and prints
        /// its text.  A tool that reports an error is printed and the command fails.
        /// </summary>
        /// <param name="tool">The tool's name.</param>
        /// <param name="args">The arguments: <c>name=value</c> separated by <c>;</c> (a value that is JSON stays JSON), or a whole JSON object.</param>
        /// <param name="server">The server, or the last one signed in to.</param>
        [ConsoleCommand("call", "Call an MCP tool: --tool=<name> [--args=\"name=value;name=value\" or --args='{\"name\":\"value\"}'] [--server=<https url>]")]
        public void Call(string tool, string? args, string? server)
        {
            if (string.IsNullOrWhiteSpace(tool))
            {
                throw new ArgumentException("Name the tool: --tool=directory_list");
            }

            McpCommand command = Command();
            Uri? target = McpCommand.ParseServer(server);
            System.Text.Json.Nodes.JsonObject arguments = McpCommand.ParseToolArguments(args);
            using (CancellationTokenSource stop = new CancellationTokenSource())
            {
                // The first Ctrl+C stops the wait and lets bam ask the server to cancel the call; a second one ends bam at once.
                ConsoleCancelEventHandler onCancel = (sender, e) =>
                {
                    e.Cancel = !stop.IsCancellationRequested;
                    stop.Cancel();
                };
                System.Console.CancelKeyPress += onCancel;
                McpToolCallOutcome outcome;
                try
                {
                    outcome = RunCall(command, target, tool, arguments, stop.Token);
                }
                finally
                {
                    System.Console.CancelKeyPress -= onCancel;
                }

                command.WriteResult(outcome.Result);
                if (outcome.IsRefused)
                {
                    throw new McpClientException(Refusal(tool, outcome.Ending));
                }
            }
        }

        /// <summary>
        /// Runs one tool call until it ends or <paramref name="stop"/> is cancelled (Ctrl+C).  A stopped call ends with
        /// <see cref="Stopped"/>, which claims no outcome.
        /// </summary>
        /// <param name="command">The command that runs the call.</param>
        /// <param name="target">The server, or null for the last one signed in to.</param>
        /// <param name="tool">The tool's name.</param>
        /// <param name="arguments">The tool's arguments.</param>
        /// <param name="stop">Cancelled when the user stops the call.</param>
        /// <returns>How the call ended.</returns>
        /// <exception cref="McpClientException">The call was stopped; the message is <see cref="Stopped"/>.</exception>
        public static McpToolCallOutcome RunCall(McpCommand command, Uri? target, string tool, System.Text.Json.Nodes.JsonObject arguments, CancellationToken stop)
        {
            try
            {
                return command.RunCallAsync(target, tool, arguments, stop).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                throw new McpClientException(Stopped(tool));
            }
        }

        /// <summary>
        /// The line Ctrl+C ends a call with.  It claims no outcome: the tool may have run before its answer arrived (an
        /// approved call bambot already ran, or a call that needed no approval), and only the server knows.
        /// </summary>
        /// <param name="tool">The tool's name.</param>
        /// <returns>The line.</returns>
        public static string Stopped(string tool)
        {
            return $"Stopped waiting. The call to {ServerText.Printable(tool)} was cancelled, but it may already have run: the server decides. Check before calling it again.";
        }

        /// <summary>The line a refused call ends with, after the server's own answer has been printed once.</summary>
        /// <param name="tool">The tool's name.</param>
        /// <param name="ending">How the call ended.</param>
        /// <returns>The line.</returns>
        public static string Refusal(string tool, McpCallEnding ending)
        {
            return ending == McpCallEnding.Failed
                ? $"The tool {ServerText.Printable(tool)} reported an error."
                : $"The call to {ServerText.Printable(tool)} ended without running it this time ({ending}).";
        }

        /// <summary><c>bam mcp logout [--server=...]</c>: forgets the server's client id, key and sign-in.</summary>
        /// <param name="server">The server, or the last one signed in to.</param>
        [ConsoleCommand("logout", "Forget an MCP server's sign-in: [--server=<https url>]")]
        public void Logout(string? server)
        {
            Message.PrintLine(Command().Logout(McpCommand.ParseServer(server)));
        }

        private static McpCommand Command()
        {
            // Redirects are never followed: they could carry a token or a tool's arguments to another host.
            return new McpCommand(new HttpClientHandler { AllowAutoRedirect = false }, new SystemBrowserLauncher(), TimeProvider.System, new McpCredentialStore(McpCredentialStore.DefaultRoot), System.Console.Out);
        }
    }
}
