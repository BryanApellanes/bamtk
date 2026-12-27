using Bam.Protocol.Client.Mcp;
using Bam.Protocol.Client.Oauth;

namespace Bam.Mcp
{
    /// <summary>
    /// What <c>bam mcp call</c> shows while a call waits for an approval: the link, opened in the browser and printed in
    /// case no browser opens (as <c>bam mcp login</c> does), and a short line now and then.  Server text is printed with
    /// control characters and direction overrides removed.
    /// </summary>
    public sealed class McpApprovalConsole : IMcpApprovalPresenter
    {
        private readonly TextWriter _output;
        private readonly IBrowserLauncher _browser;

        /// <summary>Makes the presenter.</summary>
        /// <param name="output">Where lines are written.</param>
        /// <param name="browser">Opens the approval page.</param>
        public McpApprovalConsole(TextWriter output, IBrowserLauncher browser)
        {
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(browser);
            _output = output;
            _browser = browser;
        }

        /// <inheritdoc />
        public void ShowLink(Uri link, string? message)
        {
            ArgumentNullException.ThrowIfNull(link);
            string said = string.IsNullOrWhiteSpace(message) ? string.Empty : $" ({ServerText.Printable(message)})";
            _output.WriteLine($"This call needs your approval{said}. Opening your browser to approve or deny it; bam waits for your answer.");
            _output.WriteLine($"If no browser opens, go to: {link.AbsoluteUri}");
            try
            {
                _browser.Open(link);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The address is printed above; a browser that won't start is no reason to stop waiting.
            }
        }

        /// <inheritdoc />
        public void RefuseLink(string url)
        {
            // Neither opened nor printed: the call stops with a message that says why.
        }

        /// <inheritdoc />
        public void WaitForOwner()
        {
            _output.WriteLine("This call waits for the owner's approval; there's nothing for you to approve. bam keeps waiting until they answer or it times out.");
        }

        /// <inheritdoc />
        public void StillWaiting(TimeSpan waited)
        {
            _output.WriteLine($"Still waiting for approval ({(int)waited.TotalSeconds} seconds so far)...");
        }

        /// <inheritdoc />
        public void BackOff(TimeSpan delay)
        {
            _output.WriteLine($"The server asked bam to slow down; trying again in {Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds))} seconds. The approval is still waiting.");
        }

        /// <inheritdoc />
        public void Cancelling()
        {
            _output.WriteLine("Stopping: asking the server to cancel the approval.");
        }
    }
}
